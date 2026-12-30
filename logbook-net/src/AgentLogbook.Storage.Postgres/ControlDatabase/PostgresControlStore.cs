using System.Text.RegularExpressions;
using AgentLogbook.Storage.ControlDatabase;
using AgentLogbook.Storage.Postgres.DedicatedDatabases;
using Dapper;
using Npgsql;

namespace AgentLogbook.Storage.Postgres.ControlDatabase;

/// <summary>The PostgreSQL control database. The data source connects to the control database with the runtime role.</summary>
public sealed partial class PostgresControlStore : IControlStore
{
	/// <summary>The default name of the shared data database.</summary>
	public const string DefaultSharedDataDatabase = "agent_logbook_data";

	private const string UserColumns =
		"id AS Id, issuer AS Issuer, subject AS Subject, display_name AS DisplayName, email AS Email, upn AS Upn, is_instance_admin AS IsInstanceAdmin, approval_status AS ApprovalStatus, request_note AS RequestNote";

	private const string TenantColumns =
		"t.id AS Id, t.slug AS Slug, t.display_name AS DisplayName, t.kind AS Kind, t.status AS Status, t.database_name AS DatabaseName";

	private readonly NpgsqlDataSource dataSource;
	private readonly string sharedDataDatabase;
	private readonly ControlStoreOptions options;
	private readonly string? bootstrapAdminEmail;
	private readonly string? bootstrapAdminSubject;

	/// <param name="dataSource">Connections to the control database.</param>
	/// <param name="sharedDataDatabase">The shared data database. No dedicated tenant can register it.</param>
	/// <param name="options">Approval mode and bootstrap Instance admin settings. Defaults to <see cref="ControlStoreOptions.Default"/>.</param>
	public PostgresControlStore(
		NpgsqlDataSource dataSource,
		string sharedDataDatabase = DefaultSharedDataDatabase,
		ControlStoreOptions? options = null)
	{
		ArgumentNullException.ThrowIfNull(dataSource);
		ArgumentException.ThrowIfNullOrWhiteSpace(sharedDataDatabase);
		this.dataSource = dataSource;
		this.sharedDataDatabase = sharedDataDatabase;
		this.options = options ?? ControlStoreOptions.Default;
		bootstrapAdminEmail = NormalizeKey(this.options.BootstrapAdminEmail);
		bootstrapAdminSubject = NullIfBlank(this.options.BootstrapAdminSubject);
	}

	public Task<SignInResult> SignInAsync(SignInIdentity identity, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(identity);
		ArgumentException.ThrowIfNullOrWhiteSpace(identity.Issuer);
		ArgumentException.ThrowIfNullOrWhiteSpace(identity.Subject);
		var issuer = identity.Issuer.Trim();
		var subject = identity.Subject.Trim();
		var lowerSubject = subject.ToLowerInvariant();
		var email = NormalizeKey(identity.Email);
		var upn = NormalizeKey(identity.Upn);
		var isBootstrapAdmin = IsBootstrapAdmin(email, subject);

		return RunAsync(async (connection, transaction) =>
		{
			// A grant for a user who has not signed in takes the same lock. Thus either the grant sees this user, or
			// this sign-in sees the pre-assignment. The fixed order stops a deadlock between two sign-ins.
			foreach (var key in new[] { $"id:{issuer.Length}:{issuer}:{subject}", lowerSubject, email, upn }.OfType<string>().Distinct().Order(StringComparer.Ordinal))
			{
				await LockIdentityKeyAsync(connection, transaction, key, cancellationToken);
			}

			// Lock every record that this sign-in can change, in one order. Without this, two users who swap an email or a
			// user principal name each hold their own record and wait for the other one. No other sign-in can add one of
			// these values to a record now, because that needs the lock on the value.
			await connection.ExecuteAsync(Command(
				"""
				SELECT 1 FROM control_users WHERE (issuer = @issuer AND subject = @subject) OR email = @email OR upn = @upn
				ORDER BY id FOR NO KEY UPDATE
				""",
				new { issuer, subject, email, upn }, transaction, cancellationToken));

			var hasPreassignment = options.ApprovalMode == AccessApprovalMode.Required
				&& !isBootstrapAdmin
				&& await connection.ExecuteScalarAsync<bool>(Command(
					"""
					SELECT EXISTS (
						SELECT 1 FROM control_tenant_preassignments
						WHERE (match_kind = 'oid' AND match_value = @lowerSubject)
							OR (match_kind = 'email' AND @email::text IS NOT NULL AND match_value = @email)
					)
					""",
					new { lowerSubject, email }, transaction, cancellationToken));

			var initialApproval = options.ApprovalMode == AccessApprovalMode.Auto || isBootstrapAdmin || hasPreassignment
				? Text(ApprovalStatus.Approved)
				: Text(ApprovalStatus.Pending);

			var claims = new
			{
				id = Guid.CreateVersion7(),
				issuer,
				subject,
				displayName = NullIfBlank(identity.DisplayName),
				email,
				upn,
				isBootstrapAdmin,
				initialApproval,
			};

			await connection.ExecuteAsync(Command(
				"""
				INSERT INTO control_users (id, issuer, subject, display_name, email, upn, is_instance_admin, approval_status)
				VALUES (@id, @issuer, @subject, @displayName, @email, @upn, @isBootstrapAdmin, @initialApproval)
				ON CONFLICT (issuer, subject) DO UPDATE SET
					display_name = COALESCE(excluded.display_name, control_users.display_name),
					email = COALESCE(excluded.email, control_users.email),
					upn = COALESCE(excluded.upn, control_users.upn),
					is_instance_admin = control_users.is_instance_admin OR excluded.is_instance_admin,
					approval_status = CASE
						WHEN excluded.is_instance_admin THEN 'approved'
						WHEN control_users.approval_status = 'pending' AND excluded.approval_status = 'approved' THEN 'approved'
						ELSE control_users.approval_status
					END,
					updated_at = now()
				WHERE (
					COALESCE(excluded.display_name, control_users.display_name),
					COALESCE(excluded.email, control_users.email),
					COALESCE(excluded.upn, control_users.upn),
					control_users.is_instance_admin OR excluded.is_instance_admin,
					CASE
						WHEN excluded.is_instance_admin THEN 'approved'
						WHEN control_users.approval_status = 'pending' AND excluded.approval_status = 'approved' THEN 'approved'
						ELSE control_users.approval_status
					END
				) IS DISTINCT FROM (
					control_users.display_name,
					control_users.email,
					control_users.upn,
					control_users.is_instance_admin,
					control_users.approval_status
				)
				""",
				claims, transaction, cancellationToken));
			// An email or user principal name names the user who signed in with it last, so other records lose it.
			await connection.ExecuteAsync(Command(
				"""
				UPDATE control_users SET email = NULLIF(email, @email), upn = NULLIF(upn, @upn), updated_at = now()
				WHERE NOT (issuer = @issuer AND subject = @subject) AND (email = @email OR upn = @upn)
				""",
				claims, transaction, cancellationToken));
			var user = (await connection.QuerySingleAsync<UserRow>(Command(
				$"SELECT {UserColumns} FROM control_users WHERE issuer = @issuer AND subject = @subject",
				new { issuer, subject }, transaction, cancellationToken))).ToUser();

			if (user.ApprovalStatus != ApprovalStatus.Approved)
			{
				return new SignInResult(user, PersonalTenant: null);
			}

			await CreatePersonalTenantAsync(connection, transaction, user, cancellationToken);
			await ActivatePreassignmentsAsync(connection, transaction, user, cancellationToken);
			var personal = await connection.QuerySingleAsync<TenantRow>(Command(
				$"SELECT {TenantColumns} FROM control_tenants t WHERE t.owner_user_id = @userId", new { userId = user.Id }, transaction, cancellationToken));

			return new SignInResult(user, personal.ToTenant());
		}, cancellationToken);
	}

	public Task<ControlUser> SetInstanceAdminAsync(Guid userId, bool isInstanceAdmin, CancellationToken cancellationToken = default) =>
		RunAsync(async (connection, transaction) =>
		{
			await LockIdentityKeyAsync(connection, transaction, "instance-admins", cancellationToken);
			var existing = (await connection.QuerySingleOrDefaultAsync<UserRow>(Command(
				$"SELECT {UserColumns} FROM control_users WHERE id = @userId FOR NO KEY UPDATE",
				new { userId }, transaction, cancellationToken)))?.ToUser()
				?? throw new ControlStoreException($"User '{userId}' does not exist.");

			if (isInstanceAdmin && existing.ApprovalStatus != ApprovalStatus.Approved)
			{
				throw new ControlStoreException("Only an approved user can be made an instance admin.");
			}

			if (!isInstanceAdmin && existing.IsInstanceAdmin)
			{
				var adminCount = await connection.ExecuteScalarAsync<long>(Command(
					"SELECT count(*) FROM control_users WHERE is_instance_admin AND approval_status = 'approved'",
					null, transaction, cancellationToken));
				if (adminCount <= 1)
				{
					throw new ControlStoreException("The instance needs at least one instance admin. Give another user the instance admin role first.");
				}
			}

			if (existing.IsInstanceAdmin == isInstanceAdmin)
			{
				return existing;
			}

			var updated = await connection.QuerySingleAsync<UserRow>(Command(
				$"UPDATE control_users SET is_instance_admin = @isInstanceAdmin, updated_at = now() WHERE id = @userId RETURNING {UserColumns}",
				new { userId, isInstanceAdmin }, transaction, cancellationToken));
			return updated.ToUser();
		}, cancellationToken);

	public Task<IReadOnlyList<ControlUser>> ListAccessRequestsAsync(ApprovalStatus? status = null, CancellationToken cancellationToken = default) =>
		RunAsync<IReadOnlyList<ControlUser>>(async (connection, transaction) =>
		{
			var rows = status is { } filter
				? await connection.QueryAsync<UserRow>(Command(
					$"SELECT {UserColumns} FROM control_users WHERE approval_status = @status ORDER BY created_at, id",
					new { status = Text(filter) }, transaction, cancellationToken))
				: await connection.QueryAsync<UserRow>(Command(
					$"SELECT {UserColumns} FROM control_users WHERE approval_status IN ('pending', 'denied') ORDER BY approval_status = 'pending' DESC, created_at, id",
					null, transaction, cancellationToken));
			return rows.Select(row => row.ToUser()).ToList();
		}, cancellationToken);

	public Task<ControlUser> UpdateAccessRequestNoteAsync(Guid userId, string? requestNote, CancellationToken cancellationToken = default)
	{
		if (requestNote?.Contains('\0') == true)
		{
			throw new ControlStoreException("The request note cannot contain a NUL character.");
		}

		var normalized = NullIfBlank(requestNote);
		if (normalized is not null && normalized.Length > ControlUser.MaxRequestNoteLength)
		{
			throw new ControlStoreException($"The request note cannot be longer than {ControlUser.MaxRequestNoteLength} characters.");
		}

		return RunAsync(async (connection, transaction) =>
		{
			var existing = (await connection.QuerySingleOrDefaultAsync<UserRow>(Command(
				$"SELECT {UserColumns} FROM control_users WHERE id = @userId FOR NO KEY UPDATE",
				new { userId }, transaction, cancellationToken)))?.ToUser()
				?? throw new ControlStoreException($"User '{userId}' does not exist.");

			if (existing.ApprovalStatus != ApprovalStatus.Pending)
			{
				throw new ControlStoreException("Only a pending access request can update its request note.");
			}

			var updated = await connection.QuerySingleAsync<UserRow>(Command(
				$"UPDATE control_users SET request_note = @requestNote, updated_at = now() WHERE id = @userId RETURNING {UserColumns}",
				new { userId, requestNote = normalized }, transaction, cancellationToken));
			return updated.ToUser();
		}, cancellationToken);
	}

	public Task<SignInResult> ApproveUserAsync(
		Guid userId,
		Guid? sharedTenantId = null,
		TenantRole? sharedTenantRole = null,
		CancellationToken cancellationToken = default)
	{
		if ((sharedTenantId is null) != (sharedTenantRole is null))
		{
			throw new ControlStoreException("Provide both a shared tenant and a role, or neither.");
		}

		return RunAsync(async (connection, transaction) =>
		{
			var existing = (await connection.QuerySingleOrDefaultAsync<UserRow>(Command(
				$"SELECT {UserColumns} FROM control_users WHERE id = @userId FOR NO KEY UPDATE",
				new { userId }, transaction, cancellationToken)))?.ToUser()
				?? throw new ControlStoreException($"User '{userId}' does not exist.");

			if (existing.ApprovalStatus == ApprovalStatus.Approved)
			{
				throw new ControlStoreException($"User '{userId}' is already approved.");
			}

			if (sharedTenantId is { } tenantId)
			{
				var locked = await LockActiveTenantAsync(connection, transaction, tenantId, cancellationToken);
				if (Parse<TenantKind>(locked.Kind) != TenantKind.Shared)
				{
					throw new ControlStoreException($"Tenant '{tenantId}' is not a shared tenant.");
				}

				await connection.ExecuteAsync(Command(
					"""
					INSERT INTO control_tenant_memberships (tenant_id, user_id, role) VALUES (@tenantId, @userId, @role)
					ON CONFLICT (tenant_id, user_id) DO UPDATE SET role = excluded.role, updated_at = now()
					""",
					new { tenantId, userId, role = Text(sharedTenantRole!.Value) }, transaction, cancellationToken));
			}

			var approved = (await connection.QuerySingleAsync<UserRow>(Command(
				$"UPDATE control_users SET approval_status = 'approved', updated_at = now() WHERE id = @userId RETURNING {UserColumns}",
				new { userId }, transaction, cancellationToken))).ToUser();

			await CreatePersonalTenantAsync(connection, transaction, approved, cancellationToken);
			await ActivatePreassignmentsAsync(connection, transaction, approved, cancellationToken);
			var personal = await connection.QuerySingleAsync<TenantRow>(Command(
				$"SELECT {TenantColumns} FROM control_tenants t WHERE t.owner_user_id = @userId",
				new { userId = approved.Id }, transaction, cancellationToken));

			return new SignInResult(approved, personal.ToTenant());
		}, cancellationToken);
	}

	public Task<ControlUser> DenyUserAsync(Guid userId, CancellationToken cancellationToken = default) =>
		RunAsync(async (connection, transaction) =>
		{
			var existing = (await connection.QuerySingleOrDefaultAsync<UserRow>(Command(
				$"SELECT {UserColumns} FROM control_users WHERE id = @userId FOR NO KEY UPDATE",
				new { userId }, transaction, cancellationToken)))?.ToUser()
				?? throw new ControlStoreException($"User '{userId}' does not exist.");

			if (existing.ApprovalStatus != ApprovalStatus.Pending)
			{
				throw new ControlStoreException($"User '{userId}' is not pending approval.");
			}

			var updated = await connection.QuerySingleAsync<UserRow>(Command(
				$"UPDATE control_users SET approval_status = 'denied', updated_at = now() WHERE id = @userId RETURNING {UserColumns}",
				new { userId }, transaction, cancellationToken));
			return updated.ToUser();
		}, cancellationToken);

	public Task<TenantAccess?> ResolveAccessAsync(Guid userId, string? tenant, CancellationToken cancellationToken = default)
	{
		Guid? tenantId = Guid.TryParse(tenant, out var parsed) ? parsed : null;
		var match = (tenant, tenantId) switch
		{
			(null, _) => "t.owner_user_id = @userId",
			(_, not null) => "t.id = @tenantId",
			_ => "t.slug = @tenant",
		};

		return RunAsync(async (connection, transaction) =>
		{
			var row = await connection.QuerySingleOrDefaultAsync<AccessRow>(Command(
				$"""
				SELECT {TenantColumns}, m.role AS Role FROM control_tenant_memberships m
				JOIN control_tenants t ON t.id = m.tenant_id
				JOIN control_users u ON u.id = m.user_id
				WHERE m.user_id = @userId AND u.approval_status = 'approved' AND t.status = 'active' AND {match}
				""",
				new { userId, tenant, tenantId }, transaction, cancellationToken));
			return row?.ToAccess();
		}, cancellationToken);
	}

	public Task<IReadOnlyList<ControlUser>> ListUsersAsync(CancellationToken cancellationToken = default) =>
		RunAsync<IReadOnlyList<ControlUser>>(async (connection, transaction) =>
			(await connection.QueryAsync<UserRow>(Command(
				$"SELECT {UserColumns} FROM control_users ORDER BY lower(COALESCE(display_name, email, upn, subject)), id",
				null, transaction, cancellationToken)))
			.Select(row => row.ToUser()).ToList(),
			cancellationToken);

	public Task<IReadOnlyList<ControlTenant>> ListTenantsAsync(TenantStatus? status = null, CancellationToken cancellationToken = default) =>
		RunAsync<IReadOnlyList<ControlTenant>>(async (connection, transaction) =>
			(await connection.QueryAsync<TenantRow>(Command(
				$"SELECT {TenantColumns} FROM control_tenants t WHERE @status::text IS NULL OR t.status = @status ORDER BY t.slug",
				new { status = status is null ? null : Text(status.Value) }, transaction, cancellationToken)))
			.Select(row => row.ToTenant()).ToList(),
			cancellationToken);

	public Task<ControlTenant> CreateSharedTenantAsync(NewTenant tenant, CancellationToken cancellationToken = default)
	{
		Validate(tenant);
		return CreateTenantAsync(tenant, databaseName: null, cancellationToken);
	}

	/// <summary>The database name of a dedicated <paramref name="tenant"/>, after the checks that do not read the control database.</summary>
	/// <param name="tenant">The tenant to register.</param>
	/// <param name="databaseName">The database, or null for <see cref="TenantSlug.DefaultDatabaseName"/>.</param>
	/// <param name="sharedDataDatabase">The shared data database. No dedicated tenant can register it.</param>
	/// <exception cref="ControlStoreException">The slug, the display name or the database name is not valid or is reserved.</exception>
	public static string DedicatedDatabaseName(NewTenant tenant, string? databaseName, string sharedDataDatabase = DefaultSharedDataDatabase)
	{
		Validate(tenant);
		var database = databaseName ?? TenantSlug.DefaultDatabaseName(tenant.Slug);
		return !DatabaseName().IsMatch(database) || database == sharedDataDatabase || PostgresDedicatedDatabase.IsServerDatabase(database)
			? throw new ControlStoreException($"'{database}' cannot be the database of a dedicated tenant.")
			: database;
	}

	public Task<ControlTenant> RegisterDedicatedTenantAsync(NewTenant tenant, string? databaseName = null, CancellationToken cancellationToken = default) =>
		CreateTenantAsync(tenant, DedicatedDatabaseName(tenant, databaseName, sharedDataDatabase), cancellationToken);

	/// <summary>
	/// Removes an archived tenant for good: its data through <paramref name="deleteData"/>, then its registration with its members and
	/// pre-assignments. The tenant row stays locked for the whole call, so nobody can enable the tenant while its data goes. When
	/// <paramref name="deleteData"/> throws, the tenant stays registered and archived, and a second call can run it again.
	/// </summary>
	/// <remarks>
	/// This is an operator action. It is not part of <see cref="IControlStore"/>, and it needs a data source that acts as the schema owner:
	/// the runtime role cannot delete a tenant.
	/// </remarks>
	/// <exception cref="ControlStoreException">The tenant is unknown or not archived.</exception>
	public Task PurgeArchivedTenantAsync(Guid tenantId, Func<ControlTenant, Task> deleteData, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(deleteData);
		return RunAsync(async (connection, transaction) =>
		{
			var row = await connection.QuerySingleOrDefaultAsync<TenantRow>(Command(
				$"SELECT {TenantColumns} FROM control_tenants t WHERE t.id = @tenantId FOR UPDATE",
				new { tenantId }, transaction, cancellationToken));
			var tenant = row?.ToTenant() ?? throw new ControlStoreException($"Tenant '{tenantId}' does not exist.");
			if (tenant.Status != TenantStatus.Archived)
			{
				throw new ControlStoreException($"Tenant '{tenant.Slug}' is not archived. Archive it first.");
			}

			await deleteData(tenant);
			return await connection.ExecuteAsync(Command("DELETE FROM control_tenants WHERE id = @tenantId", new { tenantId }, transaction, cancellationToken));
		}, cancellationToken);
	}

	private static void Validate(NewTenant tenant)
	{
		ArgumentNullException.ThrowIfNull(tenant);
		if (string.Equals(tenant.Slug, TenantSlug.ReservedDefault, StringComparison.Ordinal))
		{
			throw new ControlStoreException($"The tenant slug '{TenantSlug.ReservedDefault}' is reserved.");
		}

		if (!TenantSlug.IsValid(tenant.Slug))
		{
			throw new ControlStoreException(
				$"The tenant slug '{tenant.Slug}' is not valid. Use lowercase letters, digits and hyphens, at most {TenantSlug.MaxLength} characters, starting with a letter or digit.");
		}

		if (string.IsNullOrWhiteSpace(tenant.DisplayName))
		{
			throw new ControlStoreException("A tenant needs a display name.");
		}
	}

	/// <summary>Creates a shared tenant. It lives in <paramref name="databaseName"/>, or in the shared data database when that is null.</summary>
	private async Task<ControlTenant> CreateTenantAsync(NewTenant tenant, string? databaseName, CancellationToken cancellationToken)
	{
		try
		{
			return await RunAsync(async (connection, transaction) =>
			{
				var row = await connection.QuerySingleOrDefaultAsync<TenantRow>(Command(
					$"""
					INSERT INTO control_tenants AS t (id, slug, display_name, kind, database_name)
					SELECT @id, @slug, @displayName, 'shared', @databaseName
					WHERE @databaseName::text IS DISTINCT FROM current_database()
					RETURNING {TenantColumns}
					""",
					new { id = Guid.CreateVersion7(), slug = tenant.Slug, displayName = tenant.DisplayName.Trim(), databaseName },
					transaction, cancellationToken))
					?? throw new ControlStoreException($"'{databaseName}' is the control database.");
				var locked = await LockActiveTenantAsync(connection, transaction, row.Id, cancellationToken);
				await GrantAsync(connection, transaction, locked, tenant.FirstAdmin, TenantRole.Admin, cancellationToken);
				return row.ToTenant();
			}, cancellationToken);
		}
		catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
		{
			throw new ControlStoreException(exception.ConstraintName == "control_tenants_database_name_key"
				? $"The database '{databaseName}' belongs to another tenant."
				: $"A tenant with the slug '{tenant.Slug}' already exists.");
		}
	}

	public Task<ControlTenant> ArchiveTenantAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
		SetStatusAsync(tenantId, TenantStatus.Archived, cancellationToken);

	public Task<ControlTenant> ReenableTenantAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
		SetStatusAsync(tenantId, TenantStatus.Active, cancellationToken);

	public async Task<ControlTenant> UpdateTenantAsync(
		Guid actingUserId,
		Guid tenantId,
		string? slug,
		string? displayName,
		bool actingIsInstanceAdmin = false,
		CancellationToken cancellationToken = default)
	{
		var nextSlug = slug?.Trim();
		var nextDisplayName = displayName?.Trim();
		if (nextSlug is null && nextDisplayName is null)
		{
			throw new ControlStoreException("Provide a slug or a display name to update.");
		}

		if (nextSlug is not null && !TenantSlug.IsValid(nextSlug))
		{
			throw new ControlStoreException(
				$"The tenant slug '{nextSlug}' is not valid. Use lowercase letters, digits and hyphens, at most {TenantSlug.MaxLength} characters, starting with a letter or digit.");
		}

		if (nextDisplayName is not null && nextDisplayName.Length == 0)
		{
			throw new ControlStoreException("A tenant needs a display name.");
		}

		try
		{
			return await RunAsync(async (connection, transaction) =>
			{
				if (actingIsInstanceAdmin)
				{
					_ = await LockTenantAsync(connection, transaction, tenantId, cancellationToken)
						?? throw new ControlStoreException($"Tenant '{tenantId}' does not exist.");
				}
				else
				{
					_ = await LockTenantOfAdminAsync(connection, transaction, tenantId, actingUserId, actingIsInstanceAdmin: false, cancellationToken);
				}

				var row = await connection.QuerySingleAsync<TenantRow>(Command(
					$"""
					UPDATE control_tenants AS t
					SET slug = COALESCE(@slug, t.slug),
						display_name = COALESCE(@displayName, t.display_name),
						updated_at = now()
					WHERE t.id = @tenantId
					RETURNING {TenantColumns}
					""",
					new { tenantId, slug = nextSlug, displayName = nextDisplayName },
					transaction, cancellationToken));
				return row.ToTenant();
			}, cancellationToken);
		}
		catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
		{
			throw new ControlStoreException($"A tenant with the slug '{nextSlug}' already exists.");
		}
	}

	private Task<ControlTenant> SetStatusAsync(Guid tenantId, TenantStatus status, CancellationToken cancellationToken) =>
		RunAsync(async (connection, transaction) =>
		{
			var row = await connection.QuerySingleOrDefaultAsync<TenantRow>(Command(
				$"UPDATE control_tenants AS t SET status = @status, updated_at = now() WHERE t.id = @tenantId RETURNING {TenantColumns}",
				new { tenantId, status = Text(status) }, transaction, cancellationToken));
			return row?.ToTenant() ?? throw new ControlStoreException($"Tenant '{tenantId}' does not exist.");
		}, cancellationToken);

	public Task<TenantMembers> ListMembersAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
		RunAsync(async (connection, transaction) =>
		{
			var members = await connection.QueryAsync<MemberRow>(Command(
				"""
				SELECT u.id AS Id, u.issuer AS Issuer, u.subject AS Subject, u.display_name AS DisplayName, u.email AS Email, u.upn AS Upn,
					u.is_instance_admin AS IsInstanceAdmin, u.approval_status AS ApprovalStatus, u.request_note AS RequestNote, m.role AS Role
				FROM control_tenant_memberships m JOIN control_users u ON u.id = m.user_id
				WHERE m.tenant_id = @tenantId
				ORDER BY lower(COALESCE(u.display_name, u.email, u.upn, u.subject)), u.id
				""",
				new { tenantId }, transaction, cancellationToken));
			var preassignments = await connection.QueryAsync<PreassignmentRow>(Command(
				"""
				SELECT id AS Id, tenant_id AS TenantId, match_kind AS MatchKind, match_value AS MatchValue, role AS Role
				FROM control_tenant_preassignments WHERE tenant_id = @tenantId
				ORDER BY match_value, match_kind
				""",
				new { tenantId }, transaction, cancellationToken));
			return new TenantMembers(
				members.Select(row => row.ToMember()).ToList(),
				preassignments.Select(row => row.ToPreassignment()).ToList());
		}, cancellationToken);

	public Task<MemberGrant> AddMemberAsync(
		Guid actingUserId,
		Guid tenantId,
		MemberSelector member,
		TenantRole role,
		bool actingIsInstanceAdmin = false,
		CancellationToken cancellationToken = default) =>
		ChangeMembersAsync(actingUserId, actingIsInstanceAdmin, tenantId, (connection, transaction, tenant) =>
			GrantAsync(connection, transaction, tenant, member, role, cancellationToken), cancellationToken);

	/// <summary>
	/// <see cref="IControlStore.AddMemberAsync"/> without an acting user. It is not part of <see cref="IControlStore"/>: only a
	/// caller with no signed-in user may use it, such as an operator tool or a test that arranges data. The same holds for
	/// the other member changes without an acting user.
	/// </summary>
	public Task<MemberGrant> AddMemberAsync(Guid tenantId, MemberSelector member, TenantRole role, CancellationToken cancellationToken = default) =>
		ChangeMembersAsync(actingUserId: null, actingIsInstanceAdmin: false, tenantId, (connection, transaction, tenant) =>
			GrantAsync(connection, transaction, tenant, member, role, cancellationToken), cancellationToken);

	public Task<IReadOnlyList<TenantAccess>> ListTenantsForUserAsync(Guid userId, CancellationToken cancellationToken = default) =>
		RunAsync<IReadOnlyList<TenantAccess>>(async (connection, transaction) =>
			(await connection.QueryAsync<AccessRow>(Command(
				$"""
				SELECT {TenantColumns}, m.role AS Role FROM control_tenant_memberships m
				JOIN control_tenants t ON t.id = m.tenant_id
				JOIN control_users u ON u.id = m.user_id
				WHERE m.user_id = @userId AND u.approval_status = 'approved' AND t.status = 'active'
				ORDER BY t.owner_user_id IS DISTINCT FROM m.user_id, t.slug
				""",
				new { userId }, transaction, cancellationToken)))
			.Select(row => row.ToAccess()).ToList(),
			cancellationToken);

	public Task SetMemberRoleAsync(
		Guid actingUserId,
		Guid tenantId,
		Guid userId,
		TenantRole role,
		bool actingIsInstanceAdmin = false,
		CancellationToken cancellationToken = default) =>
		ChangeRoleAsync(actingUserId, actingIsInstanceAdmin, tenantId, userId, role, cancellationToken);

	public Task SetMemberRoleAsync(Guid tenantId, Guid userId, TenantRole role, CancellationToken cancellationToken = default) =>
		ChangeRoleAsync(actingUserId: null, actingIsInstanceAdmin: false, tenantId, userId, role, cancellationToken);

	public Task<bool> RemoveMemberAsync(Guid actingUserId, Guid tenantId, Guid userId, CancellationToken cancellationToken = default) =>
		DeleteMemberAsync(actingUserId, tenantId, userId, cancellationToken);

	public Task<bool> RemoveMemberAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken = default) =>
		DeleteMemberAsync(actingUserId: null, tenantId, userId, cancellationToken);

	public Task<bool> RemovePreassignmentAsync(
		Guid actingUserId, Guid tenantId, Guid preassignmentId, CancellationToken cancellationToken = default) =>
		DeletePreassignmentAsync(actingUserId, tenantId, preassignmentId, cancellationToken);

	public Task<bool> RemovePreassignmentAsync(Guid tenantId, Guid preassignmentId, CancellationToken cancellationToken = default) =>
		DeletePreassignmentAsync(actingUserId: null, tenantId, preassignmentId, cancellationToken);

	private Task<int> ChangeRoleAsync(Guid? actingUserId, bool actingIsInstanceAdmin, Guid tenantId, Guid userId, TenantRole role, CancellationToken cancellationToken) =>
		ChangeMembersAsync(actingUserId, actingIsInstanceAdmin, tenantId, async (connection, transaction, tenant) =>
		{
			await RequireAdminRemainsAsync(connection, transaction, tenant, userId, role, cancellationToken);
			var changed = await connection.ExecuteAsync(Command(
				"UPDATE control_tenant_memberships SET role = @role, updated_at = now() WHERE tenant_id = @tenantId AND user_id = @userId",
				new { tenantId, userId, role = Text(role) }, transaction, cancellationToken));
			return changed > 0 ? changed : throw new ControlStoreException($"User '{userId}' is not a member of the tenant.");
		}, cancellationToken);

	private Task<bool> DeleteMemberAsync(Guid? actingUserId, Guid tenantId, Guid userId, CancellationToken cancellationToken) =>
		ChangeMembersAsync(actingUserId, actingIsInstanceAdmin: false, tenantId, async (connection, transaction, tenant) =>
		{
			await RequireAdminRemainsAsync(connection, transaction, tenant, userId, newRole: null, cancellationToken);
			return await connection.ExecuteAsync(Command(
				"DELETE FROM control_tenant_memberships WHERE tenant_id = @tenantId AND user_id = @userId",
				new { tenantId, userId }, transaction, cancellationToken)) > 0;
		}, cancellationToken);

	private Task<bool> DeletePreassignmentAsync(Guid? actingUserId, Guid tenantId, Guid preassignmentId, CancellationToken cancellationToken) =>
		ChangeMembersAsync(actingUserId, actingIsInstanceAdmin: false, tenantId, async (connection, transaction, _) =>
			await connection.ExecuteAsync(Command(
				"DELETE FROM control_tenant_preassignments WHERE tenant_id = @tenantId AND id = @preassignmentId",
				new { tenantId, preassignmentId }, transaction, cancellationToken)) > 0, cancellationToken);

	/// <summary>
	/// Runs one member change on the locked tenant. An acting user must be an admin of the active tenant at this time (or an
	/// instance admin on an active shared tenant when allowed): the lock stops each other change of the members and of the
	/// status until this one ends.
	/// </summary>
	private Task<T> ChangeMembersAsync<T>(
		Guid? actingUserId, bool actingIsInstanceAdmin, Guid tenantId, Func<NpgsqlConnection, NpgsqlTransaction, LockedTenant, Task<T>> change, CancellationToken cancellationToken) =>
		RunAsync(async (connection, transaction) =>
		{
			var tenant = actingUserId is { } actor
				? await LockTenantOfAdminAsync(connection, transaction, tenantId, actor, actingIsInstanceAdmin, cancellationToken)
				: await LockActiveTenantAsync(connection, transaction, tenantId, cancellationToken);
			return await change(connection, transaction, tenant);
		}, cancellationToken);

	/// <summary>Locks the tenant row, so changes of its members run one after the other and see each other.</summary>
	private static Task<LockedTenant?> LockTenantAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid tenantId, CancellationToken cancellationToken) =>
		connection.QuerySingleOrDefaultAsync<LockedTenant>(Command(
			"SELECT id AS Id, kind AS Kind, status AS Status, owner_user_id AS OwnerUserId FROM control_tenants WHERE id = @tenantId FOR NO KEY UPDATE",
			new { tenantId }, transaction, cancellationToken));

	private static async Task<LockedTenant> LockActiveTenantAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid tenantId, CancellationToken cancellationToken)
	{
		var tenant = await LockTenantAsync(connection, transaction, tenantId, cancellationToken)
			?? throw new ControlStoreException($"Tenant '{tenantId}' does not exist.");
		return Parse<TenantStatus>(tenant.Status) == TenantStatus.Active
			? tenant
			: throw new ControlStoreException($"Tenant '{tenantId}' is archived.");
	}

	private static async Task<LockedTenant> LockTenantOfAdminAsync(
		NpgsqlConnection connection, NpgsqlTransaction transaction, Guid tenantId, Guid userId, bool actingIsInstanceAdmin, CancellationToken cancellationToken)
	{
		var tenant = await LockTenantAsync(connection, transaction, tenantId, cancellationToken);
		if (tenant is null || Parse<TenantStatus>(tenant.Status) != TenantStatus.Active)
		{
			throw TenantAccessDeniedException.NoAccess();
		}

		if (actingIsInstanceAdmin && Parse<TenantKind>(tenant.Kind) == TenantKind.Shared)
		{
			return tenant;
		}

		// A statement after the lock sees every change that committed before the lock was free.
		var role = await connection.ExecuteScalarAsync<string?>(Command(
			"SELECT role FROM control_tenant_memberships WHERE tenant_id = @tenantId AND user_id = @userId",
			new { tenantId, userId }, transaction, cancellationToken));
		return role switch
		{
			null => throw TenantAccessDeniedException.NoAccess(),
			_ when Parse<TenantRole>(role) != TenantRole.Admin => throw TenantAccessDeniedException.NotAdmin(),
			_ => tenant,
		};
	}

	private static async Task<MemberGrant> GrantAsync(
		NpgsqlConnection connection, NpgsqlTransaction transaction, LockedTenant tenant, MemberSelector member, TenantRole role, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(member);
		var value = NormalizeKey(member.Value) ?? throw new ControlStoreException("The member needs a user ID, an email address, a user principal name or an object ID.");
		var roleText = Text(role);
		if (member.Key != MemberKey.UserId)
		{
			await LockIdentityKeyAsync(connection, transaction, value, cancellationToken);
		}

		var user = await FindUserAsync(connection, transaction, member.Key, value, cancellationToken);
		if (user is null)
		{
			var kind = member.Key == MemberKey.ObjectId ? "oid" : "email";
			var preassignment = await connection.QuerySingleAsync<PreassignmentRow>(Command(
				"""
				INSERT INTO control_tenant_preassignments (id, tenant_id, match_kind, match_value, role)
				VALUES (@id, @tenantId, @kind, @value, @role)
				ON CONFLICT (tenant_id, match_kind, match_value) DO UPDATE SET role = excluded.role, updated_at = now()
				RETURNING id AS Id, tenant_id AS TenantId, match_kind AS MatchKind, match_value AS MatchValue, role AS Role
				""",
				new { id = Guid.CreateVersion7(), tenantId = tenant.Id, kind, value, role = roleText },
				transaction, cancellationToken));
			return new MemberGrant(Member: null, preassignment.ToPreassignment());
		}

		await RequireAdminRemainsAsync(connection, transaction, tenant, user.Id, role, cancellationToken);
		await connection.ExecuteAsync(Command(
			"""
			INSERT INTO control_tenant_memberships (tenant_id, user_id, role) VALUES (@tenantId, @userId, @role)
			ON CONFLICT (tenant_id, user_id) DO UPDATE SET role = excluded.role, updated_at = now()
			""",
			new { tenantId = tenant.Id, userId = user.Id, role = roleText }, transaction, cancellationToken));
		return new MemberGrant(new TenantMember(user, role), Preassignment: null);
	}

	/// <summary>Locks one email, user principal name or object ID until the transaction ends.</summary>
	private static Task<int> LockIdentityKeyAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string key, CancellationToken cancellationToken) =>
		connection.ExecuteAsync(Command("SELECT pg_advisory_xact_lock(hashtextextended(@key, 0))", new { key }, transaction, cancellationToken));

	/// <summary>The known user that the key names, or null when an email, user principal name or object ID names no user yet.</summary>
	private static async Task<ControlUser?> FindUserAsync(
		NpgsqlConnection connection, NpgsqlTransaction transaction, MemberKey key, string value, CancellationToken cancellationToken)
	{
		var userId = Guid.Empty;
		if (key == MemberKey.UserId && !Guid.TryParse(value, out userId))
		{
			throw new ControlStoreException($"'{value}' is not a user ID.");
		}

		var match = key switch
		{
			MemberKey.UserId => "id = @userId",
			MemberKey.ObjectId => "lower(subject) = @value",
			MemberKey.EmailOrUpn => "upn = @value OR email = @value",
			_ => throw new ControlStoreException($"Unknown member key '{key}'."),
		};
		// Sign-in keeps each value on one record per column. A UPN match wins over a verified email match.
		var user = (await connection.QueryFirstOrDefaultAsync<UserRow>(Command(
			$"SELECT {UserColumns} FROM control_users WHERE {match} ORDER BY upn IS NOT DISTINCT FROM @value DESC LIMIT 1",
			new { userId, value }, transaction, cancellationToken)))?.ToUser();

		return user is null && key == MemberKey.UserId
			? throw new ControlStoreException($"User '{value}' does not exist.")
			: user;
	}

	private static async Task RequireAdminRemainsAsync(
		NpgsqlConnection connection, NpgsqlTransaction transaction, LockedTenant tenant, Guid userId, TenantRole? newRole, CancellationToken cancellationToken)
	{
		if (newRole == TenantRole.Admin)
		{
			return;
		}

		if (tenant.OwnerUserId == userId)
		{
			throw new ControlStoreException("The owner of a personal tenant stays its admin.");
		}

		var isLastAdmin = await connection.ExecuteScalarAsync<bool>(Command(
			"""
			SELECT count(*) = 1 AND bool_or(user_id = @userId)
			FROM control_tenant_memberships WHERE tenant_id = @tenantId AND role = 'admin'
			""",
			new { tenantId = tenant.Id, userId }, transaction, cancellationToken));
		if (isLastAdmin)
		{
			throw new ControlStoreException("A tenant needs at least one admin. Give another member the admin role first.");
		}
	}

	/// <summary>
	/// Turns every pre-assignment that names the user into a membership. An existing membership keeps its role. When
	/// more than one pre-assignment of a tenant matches, the object ID wins over an email, and a newer one over an older one.
	/// </summary>
	private static Task<int> ActivatePreassignmentsAsync(
		NpgsqlConnection connection, NpgsqlTransaction transaction, ControlUser user, CancellationToken cancellationToken) =>
		connection.ExecuteAsync(Command(
			"""
			WITH consumed AS (
				DELETE FROM control_tenant_preassignments
				WHERE (match_kind = 'oid' AND match_value = @lowerSubject) OR (match_kind = 'email' AND match_value = ANY(@logins))
				RETURNING tenant_id, match_kind, role, updated_at
			)
			INSERT INTO control_tenant_memberships (tenant_id, user_id, role)
			SELECT DISTINCT ON (tenant_id) tenant_id, @userId, role FROM consumed
			ORDER BY tenant_id, match_kind = 'oid' DESC, updated_at DESC
			ON CONFLICT (tenant_id, user_id) DO NOTHING
			""",
			new { userId = user.Id, lowerSubject = user.Subject.ToLowerInvariant(), logins = new[] { user.Email, user.Upn }.OfType<string>().ToArray() },
			transaction, cancellationToken));

	private static async Task CreatePersonalTenantAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, ControlUser user, CancellationToken cancellationToken)
	{
		var tenantId = Guid.CreateVersion7();
		var baseSlug = TenantSlug.PersonalSlug(tenantId);
		var displayName = user.DisplayName ?? user.Upn ?? user.Email ?? "Personal";
		for (var suffix = 1; ; suffix++)
		{
			var slug = suffix == 1 ? baseSlug : $"{baseSlug}-{suffix}";
			var created = await connection.ExecuteAsync(Command(
				"""
				INSERT INTO control_tenants (id, slug, display_name, kind, owner_user_id)
				VALUES (@tenantId, @slug, @displayName, 'personal', @userId)
				ON CONFLICT DO NOTHING
				""",
				new { tenantId, slug, displayName, userId = user.Id },
				transaction, cancellationToken));
			if (created > 0)
			{
				break;
			}

			if (await connection.QueryFirstOrDefaultAsync<int?>(Command(
				"SELECT 1 FROM control_tenants WHERE owner_user_id = @userId LIMIT 1",
				new { userId = user.Id }, transaction, cancellationToken)) is not null)
			{
				return;
			}
		}

		await connection.ExecuteAsync(Command(
			"INSERT INTO control_tenant_memberships (tenant_id, user_id, role) VALUES (@tenantId, @userId, 'admin')",
			new { tenantId, userId = user.Id }, transaction, cancellationToken));
	}

	private async Task<T> RunAsync<T>(Func<NpgsqlConnection, NpgsqlTransaction, Task<T>> work, CancellationToken cancellationToken)
	{
		await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
		await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
		await connection.ExecuteAsync(Command(
			"SELECT set_config('lock_timeout', @lockTimeout, true)", new { lockTimeout = TenantTransaction.LockTimeout }, transaction, cancellationToken));
		try
		{
			var result = await work(connection, transaction);
			await transaction.CommitAsync(cancellationToken);
			return result;
		}
		catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.LockNotAvailable)
		{
			throw new ControlStoreException($"Another operation holds a lock on this data and did not finish in {TenantTransaction.LockTimeout}. Nothing was changed. Try again in a moment.");
		}
	}

	private static CommandDefinition Command(string sql, object? parameters, NpgsqlTransaction transaction, CancellationToken cancellationToken) =>
		new(sql, parameters, transaction, cancellationToken: cancellationToken);

	private bool IsBootstrapAdmin(string? normalizedEmail, string subject) =>
		(bootstrapAdminEmail is not null && string.Equals(normalizedEmail, bootstrapAdminEmail, StringComparison.Ordinal))
		|| (bootstrapAdminSubject is not null && string.Equals(subject, bootstrapAdminSubject, StringComparison.Ordinal));

	/// <summary>Email addresses, user principal names, and legacy object IDs are compared without case, so they are stored in lower case.</summary>
	private static string? NormalizeKey(string? value) => NullIfBlank(value)?.ToLowerInvariant();

	private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

	private static string Text<TEnum>(TEnum value)
		where TEnum : struct, Enum => value.ToString().ToLowerInvariant();

	private static TEnum Parse<TEnum>(string value)
		where TEnum : struct, Enum => Enum.Parse<TEnum>(value, ignoreCase: true);

	/// <summary>A lowercase database name that needs no escaping in a connection string and fits in a PostgreSQL identifier.</summary>
	[GeneratedRegex("^[a-z_][a-z0-9_-]{0,62}\\z")]
	private static partial Regex DatabaseName();

	private record UserRow(
		Guid Id,
		string Issuer,
		string Subject,
		string? DisplayName,
		string? Email,
		string? Upn,
		bool IsInstanceAdmin,
		string ApprovalStatus,
		string? RequestNote)
	{
		public ControlUser ToUser() => new(
			Id, Issuer, Subject, DisplayName, Email, Upn, IsInstanceAdmin, Parse<ApprovalStatus>(ApprovalStatus), RequestNote);
	}

	private record TenantRow(Guid Id, string Slug, string DisplayName, string Kind, string Status, string? DatabaseName)
	{
		public ControlTenant ToTenant() => new(Id, Slug, DisplayName, Parse<TenantKind>(Kind), Parse<TenantStatus>(Status), DatabaseName);
	}

	private sealed record AccessRow(Guid Id, string Slug, string DisplayName, string Kind, string Status, string? DatabaseName, string Role)
		: TenantRow(Id, Slug, DisplayName, Kind, Status, DatabaseName)
	{
		public TenantAccess ToAccess() => new(ToTenant(), Parse<TenantRole>(Role));
	}

	private sealed record LockedTenant(Guid Id, string Kind, string Status, Guid? OwnerUserId);

	private sealed record MemberRow(
		Guid Id,
		string Issuer,
		string Subject,
		string? DisplayName,
		string? Email,
		string? Upn,
		bool IsInstanceAdmin,
		string ApprovalStatus,
		string? RequestNote,
		string Role)
		: UserRow(Id, Issuer, Subject, DisplayName, Email, Upn, IsInstanceAdmin, ApprovalStatus, RequestNote)
	{
		public TenantMember ToMember() => new(ToUser(), Parse<TenantRole>(Role));
	}

	private sealed record PreassignmentRow(Guid Id, Guid TenantId, string MatchKind, string MatchValue, string Role)
	{
		public TenantPreassignment ToPreassignment() => new(
			Id, TenantId, new MemberSelector(MatchKind == "oid" ? MemberKey.ObjectId : MemberKey.EmailOrUpn, MatchValue), Parse<TenantRole>(Role));
	}
}
