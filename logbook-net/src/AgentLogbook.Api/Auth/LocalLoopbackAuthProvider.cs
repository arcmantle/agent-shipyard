using System.Net;
using System.Security.Cryptography;
using System.Text;
using AgentLogbook.Core.Rpc;
using Microsoft.AspNetCore.Http;

namespace AgentLogbook.Api.Auth;

/// <summary>A built-in or custom local Dev user identity.</summary>
/// <param name="Name">The canonical persona key (for example <c>alice</c> or <c>bob</c>).</param>
/// <param name="DisplayName">The display name shown in the UI and user directory.</param>
/// <param name="ObjectId">The deterministic lowercase GUID object ID.</param>
/// <param name="Email">The synthetic local email address.</param>
/// <param name="Upn">The synthetic local user principal name.</param>
public sealed record LocalDevUserPersona(string Name, string DisplayName, string ObjectId, string Email, string Upn);

/// <summary>
/// Local loopback authentication provider for two-database local mode. Loopback requests without <see cref="RpcWire.DevUserHeader"/>
/// auto-authenticate as the OS user with <c>Logbook.Admin</c> (<see cref="ApiIdentity.IsInstanceAdmin"/> = true). Loopback requests with
/// <see cref="RpcWire.DevUserHeader"/> authenticate as a built-in non-admin Dev user (such as <c>alice</c> or <c>bob</c>) or a custom name
/// with a deterministic GUID object ID and non-admin instance role. Non-loopback requests are rejected.
/// </summary>
public sealed class LocalLoopbackAuthProvider : IAuthProvider
{
	public const string Provider = "local";
	private const string LocalDomain = "local.agent-logbook";
	private const string DevUserDomain = "dev.local.agent-logbook";
	private const int MaxDevUserNameLength = 128;

	private static readonly IReadOnlyList<LocalDevUserPersona> BuiltIns =
	[
		CreateDevPersona("alice", "Alice"),
		CreateDevPersona("bob", "Bob"),
	];

	private static readonly Dictionary<string, LocalDevUserPersona> BuiltInsByName =
		BuiltIns.ToDictionary(persona => persona.Name, StringComparer.OrdinalIgnoreCase);

	private LocalLoopbackAuthProvider(string osUserName, ApiIdentity defaultIdentity)
	{
		OsUserName = osUserName;
		DefaultIdentity = defaultIdentity;
	}

	/// <summary>Built-in non-admin Dev user personas available in local loopback mode.</summary>
	public static IReadOnlyList<LocalDevUserPersona> BuiltInPersonas => BuiltIns;

	/// <summary>The OS user name that owns the default local <c>Logbook.Admin</c> identity.</summary>
	public string OsUserName { get; }

	/// <summary>The default identity used for loopback requests without <see cref="RpcWire.DevUserHeader"/>.</summary>
	public ApiIdentity DefaultIdentity { get; }

	public object Metadata => new
	{
		provider = Provider,
		user = OsUserName,
		devUsers = BuiltIns.Select(persona => persona.Name).ToArray(),
	};

	public bool RequiresLoopback => true;

	/// <summary>Explicitly enables local loopback authentication for the OS user <paramref name="osUserName"/>.</summary>
	public static LocalLoopbackAuthProvider Enable(string osUserName)
	{
		if (string.IsNullOrWhiteSpace(osUserName))
		{
			throw new ArgumentException("The OS user name must not be empty.", nameof(osUserName));
		}

		var trimmed = osUserName.Trim();
		var normalized = trimmed.ToLowerInvariant();
		var email = ToLocalEmail(normalized, LocalDomain);
		var identity = new ApiIdentity(
			TenantId: "local",
			UserName: DeterministicObjectId("os", normalized),
			DisplayName: trimmed,
			Email: email,
			Upn: email,
			IsInstanceAdmin: true)
		{
			Issuer = Provider,
		};
		return new LocalLoopbackAuthProvider(trimmed, identity);
	}

	public ValueTask<ApiIdentity?> AuthenticateAsync(HttpContext context)
	{
		if (context.Connection.RemoteIpAddress is not { } remote || !IsLoopback(remote))
		{
			return ValueTask.FromResult<ApiIdentity?>(null);
		}

		if (!context.Request.Headers.TryGetValue(RpcWire.DevUserHeader, out var values))
		{
			return ValueTask.FromResult<ApiIdentity?>(DefaultIdentity);
		}

		if (values.Count != 1)
		{
			return ValueTask.FromResult<ApiIdentity?>(null);
		}

		var raw = values[0];
		if (string.IsNullOrWhiteSpace(raw))
		{
			return ValueTask.FromResult<ApiIdentity?>(null);
		}

		var trimmed = raw.Trim();
		if (trimmed.Length > MaxDevUserNameLength || ContainsControlCharacter(trimmed))
		{
			return ValueTask.FromResult<ApiIdentity?>(null);
		}

		return ValueTask.FromResult<ApiIdentity?>(ResolveDevUser(trimmed));
	}

	/// <summary>Resolves a built-in or custom Dev user name into a deterministic non-admin <see cref="ApiIdentity"/>.</summary>
	public static ApiIdentity ResolveDevUser(string name)
	{
		if (string.IsNullOrWhiteSpace(name))
		{
			throw new ArgumentException("The Dev user name must not be empty.", nameof(name));
		}

		var trimmed = name.Trim();
		var persona = BuiltInsByName.TryGetValue(trimmed, out var builtIn)
			? builtIn
			: CreateDevPersona(trimmed.ToLowerInvariant(), trimmed);
		return new ApiIdentity(
			TenantId: "local",
			UserName: persona.ObjectId,
			DisplayName: persona.DisplayName,
			Email: persona.Email,
			Upn: persona.Upn,
			IsInstanceAdmin: false)
		{
			Issuer = Provider,
		};
	}

	/// <summary>Computes a deterministic lowercase RFC 4122 GUID (<c>D</c> format) for a local user kind and normalized name.</summary>
	public static string DeterministicObjectId(string kind, string normalizedName)
	{
		var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"agent-logbook:local-loopback:{kind}:{normalizedName}"));
		Span<byte> bytes = stackalloc byte[16];
		hash.AsSpan(0, 16).CopyTo(bytes);
		// Set version 8 (custom deterministic) and RFC 4122 variant bits so the value is a valid canonical GUID.
		bytes[6] = (byte)((bytes[6] & 0x0F) | 0x80);
		bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
		return new Guid(bytes, bigEndian: true).ToString("D");
	}

	private static LocalDevUserPersona CreateDevPersona(string normalizedName, string displayName)
	{
		var email = ToLocalEmail(normalizedName, DevUserDomain);
		return new LocalDevUserPersona(
			normalizedName,
			displayName,
			DeterministicObjectId("dev", normalizedName),
			email,
			email);
	}

	private static string ToLocalEmail(string normalizedName, string domain)
	{
		if (normalizedName.Contains('@', StringComparison.Ordinal) && !normalizedName.Any(char.IsWhiteSpace))
		{
			return normalizedName;
		}

		var builder = new StringBuilder(normalizedName.Length);
		foreach (var ch in normalizedName)
		{
			if (char.IsAsciiLetterOrDigit(ch) || ch is '.' or '-' or '_')
			{
				builder.Append(ch);
			}
			else if (builder.Length > 0 && builder[^1] != '-')
			{
				builder.Append('-');
			}
		}

		var localPart = builder.ToString().Trim('-');
		if (localPart.Length == 0)
		{
			localPart = "user";
		}

		return $"{localPart}@{domain}";
	}

	private static bool IsLoopback(IPAddress address) =>
		IPAddress.IsLoopback(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address);

	private static bool ContainsControlCharacter(string value)
	{
		foreach (var ch in value)
		{
			if (char.IsControl(ch))
			{
				return true;
			}
		}

		return false;
	}
}
