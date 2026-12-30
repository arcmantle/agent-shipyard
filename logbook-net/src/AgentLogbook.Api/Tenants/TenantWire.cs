using AgentLogbook.Api.Rpc;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage.ControlDatabase;

namespace AgentLogbook.Api.Tenants;

/// <summary>
/// The wire form of the control database records, and the checks of the values that a management request holds. A refused
/// value is a <see cref="ControlStoreException"/>: its message is for the caller.
/// </summary>
internal static class TenantWire
{
	public static AccessibleTenant Accessible(TenantAccess access) => new(
		access.Tenant.DataTenantId, access.Tenant.Slug, access.Tenant.DisplayName, Text(access.Tenant.Kind), Text(access.Role));

	public static HostedTenantRecord Hosted(ControlTenant tenant) => new(
		tenant.DataTenantId, tenant.Slug, tenant.DisplayName, Text(tenant.Kind), Text(tenant.Status), tenant.DedicatedDatabase);

	public static KnownUserRecord User(ControlUser user) =>
		new(user.Id.ToString("D"), user.Subject, user.DisplayName, user.Email, user.Upn);

	public static AccessRequestRecord AccessRequest(ControlUser user) => new(
		user.Id.ToString("D"),
		user.Subject,
		user.DisplayName,
		user.Email,
		user.Upn,
		Text(user.ApprovalStatus),
		user.RequestNote,
		user.IsInstanceAdmin);

	public static TenantMemberRecord Member(TenantMember member) => new(User(member.User), Text(member.Role));

	public static TenantPreassignmentRecord Preassignment(TenantPreassignment preassignment)
	{
		var byObjectId = preassignment.Match.Key == MemberKey.ObjectId;
		return new TenantPreassignmentRecord(
			preassignment.Id.ToString("D"),
			byObjectId ? null : preassignment.Match.Value,
			byObjectId ? preassignment.Match.Value : null,
			Text(preassignment.Role));
	}

	public static string Text<TEnum>(TEnum value)
		where TEnum : struct, Enum => value.ToString().ToLowerInvariant();

	public static TenantRole Role(string? role) => role switch
	{
		"reader" => TenantRole.Reader,
		"writer" => TenantRole.Writer,
		"admin" => TenantRole.Admin,
		_ => throw new ControlStoreException("The role must be reader, writer or admin."),
	};

	public static TenantStatus? StatusFilter(string? status) => status switch
	{
		null => null,
		"active" => TenantStatus.Active,
		"archived" => TenantStatus.Archived,
		_ => throw new ControlStoreException("The status must be active or archived."),
	};

	public static ApprovalStatus? AccessRequestStatusFilter(string? status) => status switch
	{
		null => null,
		"pending" => ApprovalStatus.Pending,
		"denied" => ApprovalStatus.Denied,
		_ => throw new ControlStoreException("The status must be pending or denied."),
	};

	public static Guid Id(string? value, string name) =>
		Guid.TryParse(value, out var id) ? id : throw new ControlStoreException($"The request needs {name}.");

	public static MemberSelector Selector(TenantMemberSelector? selector) =>
		(NullIfBlank(selector?.UserId), NullIfBlank(selector?.EmailOrUpn), NullIfBlank(selector?.ObjectId)) switch
		{
			({ } userId, null, null) => new MemberSelector(MemberKey.UserId, userId),
			(null, { } login, null) => new MemberSelector(MemberKey.EmailOrUpn, Login(login)),
			(null, null, { } objectId) => new MemberSelector(MemberKey.ObjectId, ObjectId(objectId)),
			_ => throw new ControlStoreException("Name the user with exactly one of userId, emailOrUpn or objectId."),
		};

	/// <summary>The text, when the control database can hold it.</summary>
	public static string? Storable(string? value) => value?.Contains('\0') == true
		? throw new ControlStoreException("The request holds a NUL character.")
		: value;

	/// <summary>The ID of the caller in the control database. Only a routed hosted request has it.</summary>
	public static Guid Caller(RpcCall call) =>
		call.Identity.ControlUserId ?? throw new RpcAccessDeniedException("This operation requires a hosted login.");

	/// <summary>The recorded control-database user of the caller. Only a routed hosted request has it.</summary>
	public static ControlUser CallerUser(RpcCall call) =>
		call.Identity.ControlUser ?? throw new RpcAccessDeniedException("This operation requires a hosted login.");

	/// <summary>The longest email address or user principal name. A longer value does not fit in the index of the pre-assignments.</summary>
	private const int MaxLoginLength = 320;

	private static string Login(string login) => Storable(login)!.Length <= MaxLoginLength
		? login
		: throw new ControlStoreException($"The email address or user principal name is longer than {MaxLoginLength} characters.");

	/// <summary>A sign-in records the object ID of the token, which has this form. Another value never matches a user.</summary>
	private static string ObjectId(string objectId) => Guid.TryParseExact(objectId, "D", out _)
		? objectId
		: throw new ControlStoreException("An Entra object ID is a GUID such as 00000000-0000-0000-0000-000000000000.");

	private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
