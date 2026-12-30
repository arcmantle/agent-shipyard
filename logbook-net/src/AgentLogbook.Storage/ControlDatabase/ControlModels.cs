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

/// <summary>Whether first-time authenticated users require Instance admin approval before receiving a personal tenant.</summary>
public enum AccessApprovalMode
{
	Required,
	Auto,
}

/// <summary>The request-access approval state of a hosted user in the control database.</summary>
public enum ApprovalStatus
{
	Pending,
	Approved,
	Denied,
}

/// <summary>Configuration for <see cref="IControlStore"/> sign-in approval and bootstrap Instance admin seeding.</summary>
/// <param name="ApprovalMode">Whether unapproved first-time users wait in <see cref="ApprovalStatus.Pending"/> or auto-approve.</param>
/// <param name="BootstrapAdminEmail">Optional verified email that receives <c>is_instance_admin</c> and auto-approval on sign-in.</param>
/// <param name="BootstrapAdminSubject">Optional external subject that receives <c>is_instance_admin</c> and auto-approval on sign-in.</param>
public sealed record ControlStoreOptions(
	AccessApprovalMode ApprovalMode = AccessApprovalMode.Required,
	string? BootstrapAdminEmail = null,
	string? BootstrapAdminSubject = null)
{
	public static ControlStoreOptions Default { get; } = new();

	/// <summary>
	/// Parses the <c>ACCESS_APPROVAL_MODE</c> configuration value (<c>required</c> or <c>auto</c>).
	/// Blank or null values default to <see cref="AccessApprovalMode.Required"/>.
	/// </summary>
	/// <exception cref="ArgumentException">The value is neither <c>required</c> nor <c>auto</c>.</exception>
	public static AccessApprovalMode ParseApprovalMode(string? value)
	{
		if (string.IsNullOrWhiteSpace(value))
		{
			return AccessApprovalMode.Required;
		}

		return value.Trim().ToLowerInvariant() switch
		{
			"required" => AccessApprovalMode.Required,
			"auto" => AccessApprovalMode.Auto,
			_ => throw new ArgumentException($"Invalid ACCESS_APPROVAL_MODE '{value.Trim()}'. Expected 'required' or 'auto'.", nameof(value)),
		};
	}
}

/// <summary>The identity claims that the authentication provider proved for one sign-in.</summary>
/// <param name="Issuer">The OIDC issuer (<c>iss</c>) that authenticated the user.</param>
/// <param name="Subject">The external subject (<c>sub</c> or configured subject claim) within <paramref name="Issuer"/>.</param>
/// <param name="DisplayName">The display name claim.</param>
/// <param name="Email">The verified email claim, or null when unverified or absent.</param>
/// <param name="Upn">The user principal name claim.</param>
public sealed record SignInIdentity(
	string Issuer,
	string Subject,
	string? DisplayName = null,
	string? Email = null,
	string? Upn = null);

/// <summary>A user that the control database recorded at sign-in.</summary>
public sealed record ControlUser(
	Guid Id,
	string Issuer,
	string Subject,
	string? DisplayName,
	string? Email,
	string? Upn,
	bool IsInstanceAdmin = false,
	ApprovalStatus ApprovalStatus = ApprovalStatus.Approved,
	string? RequestNote = null)
{
	/// <summary>Maximum length of an access-request note.</summary>
	public const int MaxRequestNoteLength = 500;
}

/// <summary>A tenant and the data database that holds it.</summary>
/// <param name="DedicatedDatabase">The database of a dedicated tenant, or null for the shared data database.</param>
public sealed record ControlTenant(Guid Id, string Slug, string DisplayName, TenantKind Kind, TenantStatus Status, string? DedicatedDatabase)
{
	/// <summary>The tenant ID of the rows of this tenant in its data database.</summary>
	public string DataTenantId => Id.ToString("D");
}

/// <summary>A tenant that a user can use, with the role of the user in it.</summary>
public sealed record TenantAccess(ControlTenant Tenant, TenantRole Role);

/// <summary>The recorded user and their personal tenant, or null when the user is not yet approved.</summary>
public sealed record SignInResult(ControlUser User, ControlTenant? PersonalTenant);
