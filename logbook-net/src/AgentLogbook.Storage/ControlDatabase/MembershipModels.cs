namespace AgentLogbook.Storage.ControlDatabase;

/// <summary>The kind of value that names a user in a <see cref="MemberSelector"/>.</summary>
public enum MemberKey
{
	/// <summary>The ID of a user who has signed in.</summary>
	UserId,

	/// <summary>An email address or a user principal name.</summary>
	EmailOrUpn,

	/// <summary>An Entra object ID.</summary>
	ObjectId,
}

/// <summary>Names one user for a membership. An email, user principal name or object ID can name a user who has not signed in.</summary>
public sealed record MemberSelector(MemberKey Key, string Value)
{
	public static MemberSelector User(Guid userId) => new(MemberKey.UserId, userId.ToString("D"));
}

/// <summary>A user with a role in a tenant.</summary>
public sealed record TenantMember(ControlUser User, TenantRole Role);

/// <summary>A role that waits for the first sign-in of the user that <paramref name="Match"/> names.</summary>
public sealed record TenantPreassignment(Guid Id, Guid TenantId, MemberSelector Match, TenantRole Role);

/// <summary>The members of a tenant and its pre-assignments that have no sign-in yet.</summary>
public sealed record TenantMembers(IReadOnlyList<TenantMember> Members, IReadOnlyList<TenantPreassignment> Preassignments);

/// <summary>The result of adding a member: exactly one of the two properties has a value.</summary>
/// <param name="Member">The membership of a known user.</param>
/// <param name="Preassignment">The pre-assignment of a user who has not signed in.</param>
public sealed record MemberGrant(TenantMember? Member, TenantPreassignment? Preassignment);

/// <summary>A tenant to create. <paramref name="FirstAdmin"/> is the first tenant admin, so someone can manage the members.</summary>
public sealed record NewTenant(string Slug, string DisplayName, MemberSelector FirstAdmin);
