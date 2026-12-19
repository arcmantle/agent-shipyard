using System.Globalization;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage.Postgres.Workspaces;
using Dapper;
using Npgsql;

namespace AgentLogbook.Storage.Postgres.ExternalTracker;

/// <summary>
/// Generic External-tracker link storage for one tenant and resolved project.
/// Every operation runs inside a single tenant-scoped RLS transaction.
/// </summary>
public static class ExternalTrackerLinkStore
{
	public static Task<ExternalTrackerLinkRecord> CreateAsync(
		NpgsqlDataSource dataSource,
		string tenantId,
		string? projectIdentity,
		CreateExternalTrackerLinkRequest request,
		TimeProvider? timeProvider = null,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(request);
		return RunAsync(dataSource, tenantId, projectIdentity, timeProvider, session => session.CreateAsync(request), cancellationToken);
	}

	public static Task<ExternalTrackerLinkRecord?> GetAsync(
		NpgsqlDataSource dataSource,
		string tenantId,
		string? projectIdentity,
		string initiativeId,
		string provider,
		TimeProvider? timeProvider = null,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(initiativeId);
		ArgumentNullException.ThrowIfNull(provider);
		return RunAsync(dataSource, tenantId, projectIdentity, timeProvider, session => session.GetAsync(initiativeId, provider), cancellationToken);
	}

	public static Task<IReadOnlyList<ExternalTrackerLinkRecord>> ListByInitiativeAsync(
		NpgsqlDataSource dataSource,
		string tenantId,
		string? projectIdentity,
		string initiativeId,
		TimeProvider? timeProvider = null,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(initiativeId);
		return RunAsync(dataSource, tenantId, projectIdentity, timeProvider, session => session.ListByInitiativeAsync(initiativeId), cancellationToken);
	}

	public static Task<ExternalTrackerLinkRecord> RelinkAsync(
		NpgsqlDataSource dataSource,
		string tenantId,
		string? projectIdentity,
		RelinkExternalTrackerLinkRequest request,
		TimeProvider? timeProvider = null,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(request);
		return RunAsync(dataSource, tenantId, projectIdentity, timeProvider, session => session.RelinkAsync(request), cancellationToken);
	}

	public static Task<ExternalTrackerLinkRecord> UpdatePushMetadataAsync(
		NpgsqlDataSource dataSource,
		string tenantId,
		string? projectIdentity,
		UpdateExternalTrackerLinkPushRequest request,
		TimeProvider? timeProvider = null,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(request);
		return RunAsync(dataSource, tenantId, projectIdentity, timeProvider, session => session.UpdatePushMetadataAsync(request), cancellationToken);
	}

	public static Task<bool> DeleteAsync(
		NpgsqlDataSource dataSource,
		string tenantId,
		string? projectIdentity,
		string initiativeId,
		string provider,
		TimeProvider? timeProvider = null,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(initiativeId);
		ArgumentNullException.ThrowIfNull(provider);
		return RunAsync(dataSource, tenantId, projectIdentity, timeProvider, session => session.DeleteAsync(initiativeId, provider), cancellationToken);
	}

	private static Task<T> RunAsync<T>(
		NpgsqlDataSource dataSource,
		string tenantId,
		string? projectIdentity,
		TimeProvider? timeProvider,
		Func<Session, Task<T>> work,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(dataSource);
		ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
		var clock = timeProvider ?? TimeProvider.System;
		return TenantTransaction.RunAsync(
			dataSource,
			tenantId,
			async (connection, transaction) =>
			{
				var workspace = new TenantWorkspace(connection, transaction, tenantId, cancellationToken);
				var projectId = await workspace.ResolveCurrentProjectIdAsync(projectIdentity);
				return await work(new Session(connection, transaction, tenantId, projectId, clock, cancellationToken));
			},
			cancellationToken);
	}

	private sealed class InitiativeLookupRow
	{
		public string Id { get; init; } = "";
		public string Reference { get; init; } = "";
		public string Kind { get; init; } = "";
	}

	private sealed class LinkRow
	{
		public string Id { get; init; } = "";
		public string InitiativeId { get; init; } = "";
		public string InitiativeReference { get; init; } = "";
		public string Provider { get; init; } = "";
		public string ParentExternalId { get; init; } = "";
		public string? ManagedSubtaskId { get; init; }
		public string? LastPushAt { get; init; }
		public string? LastPushHash { get; init; }
		public string CreatedAt { get; init; } = "";
		public string UpdatedAt { get; init; } = "";

		public ExternalTrackerLinkRecord ToWire() => new(
			Id,
			InitiativeId,
			InitiativeReference,
			Provider,
			ParentExternalId,
			ManagedSubtaskId,
			LastPushAt,
			LastPushHash,
			CreatedAt,
			UpdatedAt);
	}

	private sealed class Session(
		NpgsqlConnection connection,
		NpgsqlTransaction transaction,
		string tenantId,
		string projectId,
		TimeProvider clock,
		CancellationToken cancellationToken)
	{
		private const string LinkColumns = """
			links.id::text AS Id,
			links.initiative_id::text AS InitiativeId,
			init.reference AS InitiativeReference,
			links.provider AS Provider,
			links.parent_external_id AS ParentExternalId,
			links.managed_subtask_id AS ManagedSubtaskId,
			links.last_push_at AS LastPushAt,
			links.last_push_hash AS LastPushHash,
			links.created_at AS CreatedAt,
			links.updated_at AS UpdatedAt
			""";

		public async Task<ExternalTrackerLinkRecord> CreateAsync(CreateExternalTrackerLinkRequest request)
		{
			var initiative = await ResolveInitiativeAsync(request.InitiativeId);
			var provider = NormalizeProvider(request.Provider);
			var parentExternalId = NormalizeRequired(request.ParentExternalId, "ParentExternalId");
			var managedSubtaskId = NormalizeOptional(request.ManagedSubtaskId);

			await LockInitiativeAsync(initiative.Id);

			var existing = await FindLinkAsync(initiative.Id, provider);
			if (existing is not null)
			{
				throw new ExternalTrackerLinkConflictError(
					$"Initiative {initiative.Reference} already has a '{provider}' External-tracker link (parent {existing.ParentExternalId}). Use explicit relink or unlink first.",
					initiative.Id,
					initiative.Reference,
					provider,
					existing.Id,
					existing.ParentExternalId);
			}

			var id = Guid.NewGuid().ToString("D");
			var nowText = FormatTimestamp(clock.GetUtcNow());

			try
			{
				await Execute(
					"""
					INSERT INTO external_tracker_links (
						tenant_id, id, project_id, initiative_id, provider, parent_external_id,
						managed_subtask_id, last_push_at, last_push_hash, created_at, updated_at)
					VALUES (
						@tenantId, @id::uuid, @projectId::uuid, @initiativeId::uuid, @provider, @parentExternalId,
						@managedSubtaskId, NULL, NULL, @nowText, @nowText)
					""",
					new
					{
						tenantId,
						id,
						projectId,
						initiativeId = initiative.Id,
						provider,
						parentExternalId,
						managedSubtaskId,
						nowText,
					});
			}
			catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
			{
				throw new ExternalTrackerLinkConflictError(
					$"Initiative {initiative.Reference} already has a '{provider}' External-tracker link. Use explicit relink or unlink first.",
					initiative.Id,
					initiative.Reference,
					provider,
					string.Empty,
					string.Empty);
			}

			return new ExternalTrackerLinkRecord(
				id,
				initiative.Id,
				initiative.Reference,
				provider,
				parentExternalId,
				managedSubtaskId,
				null,
				null,
				nowText,
				nowText);
		}

		public async Task<ExternalTrackerLinkRecord?> GetAsync(string initiativeId, string provider)
		{
			var initiative = await ResolveInitiativeAsync(initiativeId);
			var normalizedProvider = NormalizeProvider(provider);
			var link = await FindLinkAsync(initiative.Id, normalizedProvider);
			return link?.ToWire();
		}

		public async Task<IReadOnlyList<ExternalTrackerLinkRecord>> ListByInitiativeAsync(string initiativeId)
		{
			var initiative = await ResolveInitiativeAsync(initiativeId);
			var rows = await Query<LinkRow>(
				$"""
				SELECT {LinkColumns}
				FROM external_tracker_links links
				JOIN entities init ON init.tenant_id = links.tenant_id AND init.id = links.initiative_id
				WHERE links.tenant_id = @tenantId
					AND links.project_id = @projectId::uuid
					AND links.initiative_id = @initiativeId::uuid
				ORDER BY links.provider, links.id
				""",
				new { tenantId, projectId, initiativeId = initiative.Id });
			return [.. rows.Select(row => row.ToWire())];
		}

		public async Task<ExternalTrackerLinkRecord> RelinkAsync(RelinkExternalTrackerLinkRequest request)
		{
			var initiative = await ResolveInitiativeAsync(request.InitiativeId);
			var provider = NormalizeProvider(request.Provider);
			var parentExternalId = NormalizeRequired(request.ParentExternalId, "ParentExternalId");
			var managedSubtaskId = NormalizeOptional(request.ManagedSubtaskId);

			await LockInitiativeAsync(initiative.Id);

			var existing = await FindLinkAsync(initiative.Id, provider)
				?? throw new ExternalTrackerLinkException($"No '{provider}' External-tracker link exists for initiative {initiative.Reference}.");

			var nowText = FormatTimestamp(clock.GetUtcNow());
			await Execute(
				"""
				UPDATE external_tracker_links
				SET parent_external_id = @parentExternalId,
					managed_subtask_id = @managedSubtaskId,
					last_push_at = NULL,
					last_push_hash = NULL,
					updated_at = @nowText
				WHERE tenant_id = @tenantId
					AND project_id = @projectId::uuid
					AND id = @id::uuid
				""",
				new
				{
					tenantId,
					projectId,
					id = existing.Id,
					parentExternalId,
					managedSubtaskId,
					nowText,
				});

			return new ExternalTrackerLinkRecord(
				existing.Id,
				existing.InitiativeId,
				existing.InitiativeReference,
				existing.Provider,
				parentExternalId,
				managedSubtaskId,
				null,
				null,
				existing.CreatedAt,
				nowText);
		}

		public async Task<ExternalTrackerLinkRecord> UpdatePushMetadataAsync(UpdateExternalTrackerLinkPushRequest request)
		{
			var initiative = await ResolveInitiativeAsync(request.InitiativeId);
			var provider = NormalizeProvider(request.Provider);
			var managedSubtaskId = NormalizeOptional(request.ManagedSubtaskId);
			var lastPushHash = NormalizeRequired(request.LastPushHash, "LastPushHash");

			await LockInitiativeAsync(initiative.Id);

			var existing = await FindLinkAsync(initiative.Id, provider)
				?? throw new ExternalTrackerLinkException($"No '{provider}' External-tracker link exists for initiative {initiative.Reference}.");

			var nowText = FormatTimestamp(clock.GetUtcNow());
			var lastPushAt = NormalizeOptional(request.LastPushAt) ?? nowText;
			var effectiveSubtaskId = managedSubtaskId ?? existing.ManagedSubtaskId;

			await Execute(
				"""
				UPDATE external_tracker_links
				SET managed_subtask_id = @effectiveSubtaskId,
					last_push_at = @lastPushAt,
					last_push_hash = @lastPushHash,
					updated_at = @nowText
				WHERE tenant_id = @tenantId
					AND project_id = @projectId::uuid
					AND id = @id::uuid
				""",
				new
				{
					tenantId,
					projectId,
					id = existing.Id,
					effectiveSubtaskId,
					lastPushAt,
					lastPushHash,
					nowText,
				});

			return new ExternalTrackerLinkRecord(
				existing.Id,
				existing.InitiativeId,
				existing.InitiativeReference,
				existing.Provider,
				existing.ParentExternalId,
				effectiveSubtaskId,
				lastPushAt,
				lastPushHash,
				existing.CreatedAt,
				nowText);
		}

		public async Task<bool> DeleteAsync(string initiativeId, string provider)
		{
			var initiative = await ResolveInitiativeAsync(initiativeId);
			var normalizedProvider = NormalizeProvider(provider);

			await LockInitiativeAsync(initiative.Id);

			var deleted = await Execute(
				"""
				DELETE FROM external_tracker_links
				WHERE tenant_id = @tenantId
					AND project_id = @projectId::uuid
					AND initiative_id = @initiativeId::uuid
					AND provider = @provider
				""",
				new { tenantId, projectId, initiativeId = initiative.Id, provider = normalizedProvider });
			return deleted > 0;
		}

		private Task<int> LockInitiativeAsync(string initiativeId) =>
			Execute(
				"SELECT pg_advisory_xact_lock(hashtext(@tenantId), hashtext(@initiativeId))",
				new { tenantId, initiativeId });

		private async Task<LinkRow?> FindLinkAsync(string initiativeId, string provider)
		{
			var rows = await Query<LinkRow>(
				$"""
				SELECT {LinkColumns}
				FROM external_tracker_links links
				JOIN entities init ON init.tenant_id = links.tenant_id AND init.id = links.initiative_id
				WHERE links.tenant_id = @tenantId
					AND links.project_id = @projectId::uuid
					AND links.initiative_id = @initiativeId::uuid
					AND links.provider = @provider
				LIMIT 1
				""",
				new { tenantId, projectId, initiativeId, provider });
			return rows.Count > 0 ? rows[0] : null;
		}

		private async Task<InitiativeLookupRow> ResolveInitiativeAsync(string? selector)
		{
			if (string.IsNullOrWhiteSpace(selector))
			{
				throw new ExternalTrackerLinkException("InitiativeId is required.");
			}

			var trimmed = selector.Trim();
			var rows = await Query<InitiativeLookupRow>(
				"""
				SELECT id::text AS Id, reference AS Reference, kind AS Kind
				FROM entities
				WHERE tenant_id = @tenantId AND project_id = @projectId::uuid AND tombstone = false
					AND (id::text = @trimmed OR reference = @trimmed OR short_reference = @trimmed)
				LIMIT 1
				""",
				new { tenantId, projectId, trimmed });
			if (rows.Count == 0)
			{
				throw new ExternalTrackerLinkException($"Initiative not found: {trimmed}");
			}

			if (!string.Equals(rows[0].Kind, "initiative", StringComparison.Ordinal))
			{
				throw new ExternalTrackerLinkException($"Expected initiative entity but got {rows[0].Kind}: {rows[0].Reference}");
			}

			return rows[0];
		}

		private static string NormalizeProvider(string? provider)
		{
			if (string.IsNullOrWhiteSpace(provider))
			{
				throw new ExternalTrackerLinkException("Provider is required.");
			}

			return provider.Trim().ToLowerInvariant();
		}

		private static string NormalizeRequired(string? value, string fieldName)
		{
			if (string.IsNullOrWhiteSpace(value))
			{
				throw new ExternalTrackerLinkException($"{fieldName} is required.");
			}

			return value.Trim();
		}

		private static string? NormalizeOptional(string? value) =>
			string.IsNullOrWhiteSpace(value) ? null : value.Trim();

		private static string FormatTimestamp(DateTimeOffset value) =>
			value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

		private async Task<IReadOnlyList<T>> Query<T>(string sql, object parameters) =>
			(await connection.QueryAsync<T>(new CommandDefinition(sql, parameters, transaction, cancellationToken: cancellationToken))).ToList();

		private Task<int> Execute(string sql, object parameters) =>
			connection.ExecuteAsync(new CommandDefinition(sql, parameters, transaction, cancellationToken: cancellationToken));
	}
}
