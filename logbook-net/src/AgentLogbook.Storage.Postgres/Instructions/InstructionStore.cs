using AgentLogbook.Core.Rpc;
using AgentLogbook.Instructions;
using Dapper;
using Npgsql;

namespace AgentLogbook.Storage.Postgres.Instructions;

/// <summary>
/// The instruction store: the reads (this file) and the edits (<c>InstructionStore.Edits.cs</c>). The items of a release are its defaults, changed by the owner's overrides, plus the owner's personal
/// fragments. The owner is the authentication subject of the login: row-level security shows the rows of that owner only
/// (<c>app.instruction_user_id</c>). Every read is one transaction of the tenant.
/// </summary>
public static partial class InstructionStore
{
	/// <summary>One instruction with its includes expanded.</summary>
	public static Task<RetrievedInstruction> RetrieveAsync(
		NpgsqlDataSource dataSource, string tenantId, string owner, string version, string key, CancellationToken cancellationToken = default) =>
		RetrieveAsync(dataSource, tenantId, owner, version, key, omitFragments: null, cancellationToken);

	/// <summary>One instruction with its includes expanded, omitting fragments already returned earlier in a batch.</summary>
	public static Task<RetrievedInstruction> RetrieveAsync(
		NpgsqlDataSource dataSource, string tenantId, string owner, string version, string key, IReadOnlyList<string>? omitFragments, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, owner, async session =>
		{
			var items = await session.ReadItemsAsync(version);
			var omitted = omitFragments is { Count: > 0 } ? new HashSet<string>(omitFragments, StringComparer.Ordinal) : null;
			return Assemble(version, key, items, omitFragments: omitted);
		}, cancellationToken);

	/// <summary>An instruction with pending changes in place of the saved text, with its includes expanded.</summary>
	/// <param name="changes">The pending changes. Each has a key and a text (<c>Frontmatter</c> plus <c>Body</c>).</param>
	public static Task<InstructionPreview> PreviewAsync(
		NpgsqlDataSource dataSource, string tenantId, string owner, string version, string key, IReadOnlyList<PreviewInstructionChange?>? changes, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, owner, async session =>
		{
			var items = await session.ReadItemsAsync(version);
			if (changes is not { Count: > 0 })
			{
				throw new InstructionRpcException("Instruction preview requires pending changes.");
			}

			var pending = new Dictionary<string, string>(StringComparer.Ordinal);
			foreach (var change in changes)
			{
				if (change is not { Key: { } changeKey, Body: { } changeBody } || !pending.TryAdd(changeKey, (change.Frontmatter ?? "") + changeBody))
				{
					throw new InstructionRpcException("Invalid instruction preview change or duplicate key.");
				}

				RequireItem(items, version, changeKey);
			}

			var candidates = items.Select(item => pending.TryGetValue(item.Key, out var changed) ? item with { Body = changed } : item).ToList();
			var retrieved = Assemble(version, key, candidates, structuredErrors: true);
			var (frontmatter, body) = InstructionMarkdown.Split(retrieved.Body);
			return new InstructionPreview(
				retrieved.Key, retrieved.Kind, frontmatter, body, retrieved.Source, version, retrieved.Fragments, true, [.. pending.Keys.Order(StringComparer.Ordinal)]);
		}, cancellationToken);

	/// <summary>Every instruction of a release with its source, and the release changes of an override of an older release.</summary>
	public static Task<InstructionCatalog> ListAsync(
		NpgsqlDataSource dataSource, string tenantId, string owner, string version, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, owner, async session => new InstructionCatalog(version, await session.ReadManagedItemsAsync(version)), cancellationToken);

	/// <summary>The source of one instruction, with the frontmatter and the body apart.</summary>
	public static Task<InstructionSourceDocument> ReadSourceAsync(
		NpgsqlDataSource dataSource, string tenantId, string owner, string version, string key, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, owner, async session =>
		{
			var items = await session.ReadManagedItemsAsync(version);
			var item = items.FirstOrDefault(candidate => candidate.Key == key)
				?? throw new InstructionRpcException(NotFound(version, key));
			var (frontmatter, body) = InstructionMarkdown.Split(item.Body);
			return new InstructionSourceDocument(item.Key, item.Kind, frontmatter, body, item.Source, version, item.ReleaseChanges);
		}, cancellationToken);

	private static async Task<T> RunAsync<T>(
		NpgsqlDataSource dataSource, string tenantId, string owner, Func<Session, Task<T>> work, CancellationToken cancellationToken)
	{
		if (string.IsNullOrEmpty(owner))
		{
			throw new InstructionRpcException("Instruction retrieval requires an authenticated owner.");
		}

		return await TenantTransaction.RunAsync(dataSource, tenantId, async (connection, transaction) =>
		{
			await connection.ExecuteAsync(new CommandDefinition(
				"SELECT set_config('app.instruction_user_id', @owner, true)", new { owner }, transaction, cancellationToken: cancellationToken));
			return await work(new Session(connection, transaction, tenantId, owner, cancellationToken));
		}, cancellationToken);
	}

	private static string NotFound(string version, string key) => $"Instruction not found for release {version}: {key}";

	private static SnapshotItem RequireItem(IReadOnlyList<SnapshotItem> items, string version, string key) =>
		items.FirstOrDefault(item => item.Key == key) ?? throw new InstructionRpcException(NotFound(version, key));

	private static RetrievedInstruction Assemble(string version, string key, IReadOnlyList<SnapshotItem> items, bool structuredErrors = false, IReadOnlySet<string>? omitFragments = null)
	{
		var item = RequireItem(items, version, key);
		AssembledInstruction assembled;
		try
		{
			assembled = InstructionGraph.Assemble(version, [.. items.Select(candidate => new InstructionItem(candidate.Key, candidate.Kind, candidate.Body))], key, omitFragments);
		}
		catch (InstructionException exception)
		{
			throw structuredErrors ? new InstructionRpcException(exception.Message, InstructionRpc.InvalidSourceReason, key) : new InstructionRpcException(exception.Message);
		}

		var sources = items.ToDictionary(candidate => candidate.Key, candidate => candidate.Source, StringComparer.Ordinal);
		return new RetrievedInstruction(
			item.Key, item.Kind.ToWireName(), assembled.Body, item.Source, version,
			[.. assembled.Fragments.Select(fragment => new InstructionFragmentSource(fragment, sources[fragment]))]);
	}

	private sealed record SnapshotItem(string Key, InstructionKind Kind, string Body, InstructionSource Source);

	private sealed record DefaultItem(string Version, SnapshotItem Item);

	private sealed class ItemRow
	{
		public string? ItemKey { get; init; }

		public string? Kind { get; init; }

		public string Body { get; init; } = "";

		public int Revision { get; init; }

		public string ContentHash { get; init; } = "";

		public string? DefaultVersion { get; init; }

		public bool Personal { get; init; }
	}

	private sealed class DefaultRow
	{
		public string Version { get; init; } = "";

		public string ItemKey { get; init; } = "";

		public string Kind { get; init; } = "";

		public string Body { get; init; } = "";

		public int Revision { get; init; }

		public string ContentHash { get; init; } = "";
	}

	private sealed partial class Session(NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId, string owner, CancellationToken cancellationToken)
	{
		public async Task<IReadOnlyList<SnapshotItem>> ReadItemsAsync(string version)
		{
			var rows = (await connection.QueryAsync<ItemRow>(new CommandDefinition(
				"""
				SELECT defaults.item_key AS ItemKey, defaults.kind AS Kind,
					COALESCE(overrides.body, defaults.body) AS Body,
					COALESCE(overrides.revision, (SELECT MAX(history.revision) FROM instruction_history AS history
						WHERE history.tenant_id = @tenantId AND history.user_id = @owner AND history.item_key = defaults.item_key), defaults.revision) AS Revision,
					COALESCE(overrides.content_hash, defaults.content_hash) AS ContentHash,
					overrides.default_version AS DefaultVersion, FALSE AS Personal
				FROM instruction_bundles AS bundle
				LEFT JOIN instruction_defaults AS defaults ON defaults.version = bundle.version
				LEFT JOIN instruction_overrides AS overrides ON overrides.item_key = defaults.item_key
					AND overrides.tenant_id = @tenantId AND overrides.user_id = @owner
				WHERE bundle.version = @version
				UNION ALL
				SELECT fragment.item_key, 'fragment', fragment.body, fragment.revision, fragment.content_hash, NULL, TRUE
				FROM instruction_personal_fragments AS fragment
				WHERE fragment.tenant_id = @tenantId AND fragment.user_id = @owner AND fragment.removed = FALSE
					AND fragment.revision = (SELECT MAX(history.revision) FROM instruction_personal_fragments AS history
						WHERE history.tenant_id = @tenantId AND history.user_id = @owner AND history.item_key = fragment.item_key)
					AND EXISTS (SELECT 1 FROM instruction_bundles WHERE version = @version)
				ORDER BY ItemKey
				""",
				new { tenantId, owner, version }, transaction, cancellationToken: cancellationToken))).AsList();
			if (rows.Count == 0)
			{
				throw new InstructionRpcException($"Instruction defaults unavailable for release: {version}");
			}

			var keys = new HashSet<string>(StringComparer.Ordinal);
			var items = new List<SnapshotItem>();
			foreach (var row in rows)
			{
				if (row.ItemKey is null || InstructionKinds.FromWireName(row.Kind) is not { } kind)
				{
					continue;
				}

				if (!keys.Add(row.ItemKey))
				{
					throw new InstructionRpcException($"Personal fragment conflicts with release default: {row.ItemKey}");
				}

				var source = row.Personal
					? new InstructionSource("personal", row.Revision, row.ContentHash)
					: row.DefaultVersion is null
						? new InstructionSource("default", row.Revision, row.ContentHash)
						: new InstructionSource("override", row.Revision, row.ContentHash, row.DefaultVersion);
				items.Add(new SnapshotItem(row.ItemKey, kind, row.Body, source));
			}

			return items;
		}

		public async Task<IReadOnlyList<InstructionManagedItem>> ReadManagedItemsAsync(string version)
		{
			var items = await ReadItemsAsync(version);
			var rows = await connection.QueryAsync<DefaultRow>(new CommandDefinition(
				"""
				SELECT version AS Version, item_key AS ItemKey, kind AS Kind, body AS Body, revision AS Revision, content_hash AS ContentHash FROM instruction_defaults
				WHERE version = @version OR version IN (
					SELECT default_version FROM instruction_overrides WHERE tenant_id = @tenantId AND user_id = @owner
				)
				""",
				new { tenantId, owner, version }, transaction, cancellationToken: cancellationToken));
			var defaults = rows
				.Where(row => InstructionKinds.FromWireName(row.Kind) is not null)
				.Select(row => new DefaultItem(row.Version, new SnapshotItem(
					row.ItemKey, InstructionKinds.FromWireName(row.Kind)!.Value, row.Body, new InstructionSource("default", row.Revision, row.ContentHash))))
				.ToList();
			return DescribeReleaseChanges(version, items, defaults);
		}
	}

	/// <summary>
	/// For an override of an older release, what the requested release changed: whether it is newer, whether the default text changed, and
	/// which included fragments were added, removed or changed. The includes count in the default of each release and in the owner's text.
	/// </summary>
	private static List<InstructionManagedItem> DescribeReleaseChanges(string version, IReadOnlyList<SnapshotItem> items, IReadOnlyList<DefaultItem> defaults)
	{
		var releases = new Dictionary<string, Dictionary<string, SnapshotItem>>(StringComparer.Ordinal);
		foreach (var (releaseVersion, item) in defaults.Select(entry => (entry.Version, entry.Item)))
		{
			if (!releases.TryGetValue(releaseVersion, out var release))
			{
				releases[releaseVersion] = release = new Dictionary<string, SnapshotItem>(StringComparer.Ordinal);
			}

			release[item.Key] = item;
		}

		var ownerItems = items.ToDictionary(item => item.Key, StringComparer.Ordinal);
		Dictionary<string, string> Dependencies(string key, Dictionary<string, SnapshotItem> catalog)
		{
			var result = new Dictionary<string, string>(StringComparer.Ordinal);
			var visited = new HashSet<string>(StringComparer.Ordinal);
			var pending = new Stack<string>([key]);
			while (pending.TryPop(out var current))
			{
				if (!visited.Add(current))
				{
					continue;
				}

				var bodies = new[] { catalog.GetValueOrDefault(current)?.Body, ownerItems.GetValueOrDefault(current)?.Body };
				foreach (var target in bodies.OfType<string>().SelectMany(InstructionGraph.Includes))
				{
					var personal = ownerItems.GetValueOrDefault(target);
					var fragment = catalog.GetValueOrDefault(target) ?? (personal?.Source.Type == "personal" ? personal : null);
					if (fragment is not { Kind: InstructionKind.Fragment })
					{
						continue;
					}

					result[fragment.Key] = fragment.Source.ContentHash;
					pending.Push(fragment.Key);
				}
			}

			return result;
		}

		return [.. items.Select(item =>
		{
			var managed = new InstructionManagedItem(item.Key, item.Kind.ToWireName(), item.Body, item.Source);
			if (item.Source.Type != "override" || item.Source.DefaultVersion == version)
			{
				return managed;
			}

			var baselineVersion = item.Source.DefaultVersion!;
			if (!releases.TryGetValue(baselineVersion, out var original) || !original.TryGetValue(item.Key, out var originalItem))
			{
				// An override migrated from another host or an earlier local dev build can reference a baseline release
				// that is not installed in this database. Return the override without release-change metadata.
				return managed;
			}

			if (!releases.TryGetValue(version, out var current) || !current.TryGetValue(item.Key, out var currentItem))
			{
				throw new InstructionRpcException($"Instruction default metadata unavailable for requesting release {version}: {item.Key}");
			}

			var before = Dependencies(item.Key, original);
			var after = Dependencies(item.Key, current);
			var requested = SemanticVersion.TryParse(version);
			var baseline = SemanticVersion.TryParse(baselineVersion);
			return managed with
			{
				ReleaseChanges = new InstructionReleaseChanges(
					version,
					requested is not null && baseline is not null ? requested > baseline : null,
					originalItem.Source.ContentHash != currentItem.Source.ContentHash,
					new InstructionDependencyChanges(
						[.. after.Keys.Where(key => !before.ContainsKey(key)).Order(StringComparer.Ordinal)],
						[.. before.Keys.Where(key => !after.ContainsKey(key)).Order(StringComparer.Ordinal)],
						[.. after.Keys.Where(key => before.TryGetValue(key, out var hash) && hash != after[key]).Order(StringComparer.Ordinal)]))
			};
		})];
	}
}
