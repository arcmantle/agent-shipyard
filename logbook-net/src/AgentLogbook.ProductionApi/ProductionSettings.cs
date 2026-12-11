using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentLogbook.ProductionApi;

/// <summary>A required setting is missing or wrong. The message names the setting and never contains its value.</summary>
public sealed class ProductionSettingsException(string setting) : Exception($"Invalid production configuration: {setting}")
{
	public string Setting { get; } = setting;
}

/// <summary>Where and as which role the API connects to the database. The password is never part of it.</summary>
internal sealed record DatabaseTarget(string Host, int Port, string Database, string Username);

/// <summary>One database identity of the startup setup.</summary>
internal sealed record DatabaseIdentity(string ClientId, string PrincipalId, string Role);

/// <summary>The <c>DATABASE_SETUP_CONFIG</c> setting: the three identities and the schema owner that startup setup uses.</summary>
internal sealed record DatabaseSetupConfiguration(
	DatabaseTarget Target,
	string TenantId,
	string OwnerRole,
	DatabaseIdentity Setup,
	DatabaseIdentity Runtime,
	DatabaseIdentity Migration);

/// <summary>
/// The eight settings of the deployment contract. <see cref="Parse"/> reads them from the environment and refuses to continue on a missing or
/// wrong value, before anything listens or connects. It reads no other source.
/// </summary>
internal sealed partial record ProductionSettings(
	DatabaseTarget Database,
	string DatabaseManagedIdentityClientId,
	string EntraTenantId,
	string EntraClientId,
	DatabaseSetupConfiguration? Setup,
	IPAddress Host,
	int Port,
	TimeSpan ShutdownTimeout)
{
	public const string DatabaseUrlVariable = "DATABASE_URL";
	public const string ManagedIdentityVariable = "DATABASE_MANAGED_IDENTITY_CLIENT_ID";
	public const string TenantVariable = "ENTRA_TENANT_ID";
	public const string ClientVariable = "ENTRA_CLIENT_ID";
	public const string SetupVariable = "DATABASE_SETUP_CONFIG";
	public const string HostVariable = "HOST";
	public const string PortVariable = "PORT";
	public const string ShutdownVariable = "SHUTDOWN_TIMEOUT_MS";

	public const int DefaultPort = 8080;
	public const int DefaultShutdownTimeoutMs = 10_000;
	public const int MaximumShutdownTimeoutMs = 30_000;

	/// <exception cref="ProductionSettingsException">A setting is missing or wrong.</exception>
	public static ProductionSettings Parse(Func<string, string?> getEnvironmentVariable)
	{
		ArgumentNullException.ThrowIfNull(getEnvironmentVariable);

		var database = ParseDatabaseUrl(getEnvironmentVariable(DatabaseUrlVariable), DatabaseUrlVariable);
		var managedIdentity = RequireIdentifier(getEnvironmentVariable(ManagedIdentityVariable), ManagedIdentityVariable);
		var tenantId = RequireIdentifier(getEnvironmentVariable(TenantVariable), TenantVariable);
		var clientId = RequireIdentifier(getEnvironmentVariable(ClientVariable), ClientVariable);

		var hostText = getEnvironmentVariable(HostVariable) ?? "0.0.0.0";
		var host = hostText == "localhost"
			? IPAddress.Loopback
			: IPAddress.TryParse(hostText, out var address) && !hostText.Contains('%', StringComparison.Ordinal) ? address : throw new ProductionSettingsException(HostVariable);

		var port = ParseNumber(getEnvironmentVariable(PortVariable), DefaultPort, 0, 65535, PortVariable);
		var shutdown = ParseNumber(getEnvironmentVariable(ShutdownVariable), DefaultShutdownTimeoutMs, 1, MaximumShutdownTimeoutMs, ShutdownVariable);

		var setup = getEnvironmentVariable(SetupVariable) is { } setupText
			? ParseSetup(setupText, database, managedIdentity)
			: null;
		return new ProductionSettings(database, managedIdentity, tenantId, clientId, setup, host, port, TimeSpan.FromMilliseconds(shutdown));
	}

	private static int ParseNumber(string? text, int fallback, int minimum, int maximum, string setting)
	{
		if (text is null)
		{
			return fallback;
		}

		return Digits().IsMatch(text) && int.TryParse(text, out var value) && value >= minimum && value <= maximum
			? value
			: throw new ProductionSettingsException(setting);
	}

	private static string RequireIdentifier(string? text, string setting) =>
		text is not null && Identifier().IsMatch(text) ? text : throw new ProductionSettingsException(setting);

	/// <summary>
	/// A passwordless URL of a PostgreSQL server with a user name (the setup URL has none, because each setup identity gives its own), a database, and exactly one option, <c>sslmode=verify-full</c>. The managed
	/// identity token is the only password, so a URL with a password is an error.
	/// </summary>
	internal static DatabaseTarget ParseDatabaseUrl(string? text, string setting, bool withUser = true)
	{
		if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)
			|| uri.Scheme is not ("postgres" or "postgresql")
			|| string.IsNullOrEmpty(uri.Host)
			|| (withUser ? string.IsNullOrEmpty(uri.UserInfo) || uri.UserInfo.Contains(':', StringComparison.Ordinal) : !string.IsNullOrEmpty(uri.UserInfo))
			|| uri.AbsolutePath.Length < 2 || uri.AbsolutePath.IndexOf('/', 1) >= 0
			|| !string.IsNullOrEmpty(uri.Fragment))
		{
			throw new ProductionSettingsException(setting);
		}

		var options = uri.Query.TrimStart('?').Split('&');
		if (options.Length != 1 || options[0] != "sslmode=verify-full")
		{
			throw new ProductionSettingsException(setting);
		}

		var username = Uri.UnescapeDataString(uri.UserInfo);
		var database = Uri.UnescapeDataString(uri.AbsolutePath[1..]);
		if ((withUser && username.Length == 0) || database.Length == 0)
		{
			throw new ProductionSettingsException(setting);
		}

		return new DatabaseTarget(uri.IdnHost, uri.Port < 0 ? 5432 : uri.Port, database, username);
	}

	private static DatabaseSetupConfiguration ParseSetup(string text, DatabaseTarget runtimeTarget, string runtimeClientId)
	{
		try
		{
			using var document = JsonDocument.Parse(text);
			var root = document.RootElement;
			if (root.ValueKind != JsonValueKind.Object)
			{
				throw new ProductionSettingsException(SetupVariable);
			}

			var identities = Property(root, "identities");
			var setup = ReadIdentity(identities, "setup", allowHyphen: true);
			var runtime = ReadIdentity(identities, "runtime", allowHyphen: false);
			var migration = ReadIdentity(identities, "migration", allowHyphen: false);
			var owner = Text(root, "owner_role");
			var tenantId = Text(root, "tenant_id");
			var target = ParseDatabaseUrl(Text(root, "database_url"), SetupVariable, withUser: false);

			var identityList = new[] { setup, runtime, migration };
			if (!Identifier().IsMatch(tenantId)
				|| !RoleName().IsMatch(owner) || owner.StartsWith("pg_", StringComparison.Ordinal)
				|| identityList.Any(identity => !Identifier().IsMatch(identity.ClientId) || !Identifier().IsMatch(identity.PrincipalId) || identity.Role.StartsWith("pg_", StringComparison.Ordinal))
				|| identityList.Select(identity => identity.ClientId.ToUpperInvariant()).Distinct().Count() != 3
				|| identityList.Select(identity => identity.PrincipalId.ToUpperInvariant()).Distinct().Count() != 3
				|| identityList.Select(identity => identity.Role).Append(owner).Distinct(StringComparer.Ordinal).Count() != 4
				// The setup grants the runtime role to the runtime identity. The API must connect as exactly that role and identity,
				// to the database that the setup prepares, or it would serve with an identity that setup never granted.
				|| target.Host != runtimeTarget.Host || target.Port != runtimeTarget.Port || target.Database != runtimeTarget.Database
				|| runtimeTarget.Username != runtime.Role
				|| !string.Equals(runtime.ClientId, runtimeClientId, StringComparison.OrdinalIgnoreCase))
			{
				throw new ProductionSettingsException(SetupVariable);
			}

			return new DatabaseSetupConfiguration(target, tenantId, owner, setup, runtime, migration);
		}
		catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException)
		{
			throw new ProductionSettingsException(SetupVariable);
		}

		static JsonElement Property(JsonElement element, string name) =>
			element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : throw new KeyNotFoundException(name);

		static string Text(JsonElement element, string name) =>
			Property(element, name) is { ValueKind: JsonValueKind.String } value ? value.GetString()! : throw new KeyNotFoundException(name);

		static DatabaseIdentity ReadIdentity(JsonElement identities, string kind, bool allowHyphen)
		{
			var element = Property(identities, kind);
			var role = Text(element, "role");
			return (allowHyphen ? SetupRoleName() : RoleName()).IsMatch(role)
				? new DatabaseIdentity(Text(element, "client_id"), Text(element, "principal_id"), role)
				: throw new KeyNotFoundException(kind);
		}
	}

	[GeneratedRegex("^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$", RegexOptions.IgnoreCase)]
	private static partial Regex Identifier();

	[GeneratedRegex("^[0-9]+$")]
	private static partial Regex Digits();

	[GeneratedRegex("^[a-z][a-z0-9_]{0,62}$")]
	private static partial Regex RoleName();

	[GeneratedRegex("^[a-z][a-z0-9_-]{0,62}$")]
	private static partial Regex SetupRoleName();
}
