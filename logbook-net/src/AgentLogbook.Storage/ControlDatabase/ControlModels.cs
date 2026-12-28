namespace AgentLogbook.Storage.ControlDatabase;

/// <summary>The role of a user in one tenant. A higher value includes the rights of the lower values.</summary>
public enum TenantRole
{
	Reader,
	Writer,
	Admin,
}

/// <summary>An archived tenant keeps its data but gives no access until it is re-enabled.</summary>
public enum TenantStatus
{
	Active,
	Archived,
}

/// <summary>A personal tenant belongs to one user. A shared tenant is for a team.</summary>
public enum TenantKind
{
	Personal,
	Shared,
}

/// <summary>The identity claims that the authentication provider proved for one sign-in.</summary>
/// <param name="ObjectId">The Entra <c>oid</c> of the user.</param>
/// <param name="DisplayName">The display name claim.</param>
/// <param name="Email">The email claim.</param>
/// <param name="Upn">The user principal name claim.</param>
public sealed record SignInIdentity(string ObjectId, string? DisplayName = null, string? Email = null, string? Upn = null);

/// <summary>A user that the control database recorded at sign-in.</summary>
public sealed record ControlUser(Guid Id, string ObjectId, string? DisplayName, string? Email, string? Upn);

/// <summary>A tenant and the data database that holds it.</summary>
/// <param name="DedicatedDatabase">The database of a dedicated tenant, or null for the shared data database.</param>
public sealed record ControlTenant(Guid Id, string Slug, string DisplayName, TenantKind Kind, TenantStatus Status, string? DedicatedDatabase)
{
	/// <summary>The tenant ID of the rows of this tenant in its data database.</summary>
	public string DataTenantId => Id.ToString("D");
}

/// <summary>A tenant that a user can use, with the role of the user in it.</summary>
public sealed record TenantAccess(ControlTenant Tenant, TenantRole Role);

/// <summary>The recorded user and the personal tenant of that user.</summary>
public sealed record SignInResult(ControlUser User, ControlTenant PersonalTenant);
