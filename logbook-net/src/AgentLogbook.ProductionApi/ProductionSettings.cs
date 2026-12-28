using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Npgsql;

namespace AgentLogbook.ProductionApi;

/// <summary>A required setting is missing or wrong. The message names the setting and never contains its value.</summary>
public sealed class ProductionSettingsException(string setting) : Exception($"Invalid production configuration: {setting}")
{
	public string Setting { get; } = setting;
}

/// <summary>Where and as which role the API connects to the database. The password is never part of it.</summary>
internal sealed record DatabaseTarget(string Host, int Port, string Database, string Username, SslMode SslMode = SslMode.VerifyFull);

/// <summary>A database password of a self-hosted deployment. Its text form never shows the value.</summary>
internal sealed record DatabasePassword(string Value)
{
	public override string ToString() => "[redacted]";
}

/// <summary>One database login: a managed identity (client and principal ID), or a role with a password.</summary>
internal sealed record DatabaseIdentity(string? ClientId, string? PrincipalId, string Role, DatabasePassword? Password = null);

/// <summary>The <c>DATABASE_SETUP_CONFIG</c> setting: the three identities and the schema owner that startup setup uses.</summary>
/// <param name="Target">The data database, as the setup and migration identities reach it.</param>
/// <param name="ControlDatabaseName">The database of <c>CONTROL_DATABASE_URL</c>, on the same server.</param>
internal sealed record DatabaseSetupConfiguration(
	DatabaseTarget Target,
	string ControlDatabaseName,
	string? TenantId,
	string OwnerRole,
	DatabaseIdentity Setup,
	DatabaseIdentity Runtime,
	DatabaseIdentity Migration)
{
	/// <summary>The control database, as the setup and migration identities reach it.</summary>
	public DatabaseTarget ControlTarget => Target with { Database = ControlDatabaseName };
}

/// <summary>
/// The settings of the deployment contract. <see cref="Parse"/> reads them from the environment and refuses to continue on a missing or
/// wrong value, before anything listens or connects. It reads no other source. The database login has one of two modes: a managed identity
/// (<c>DATABASE_MANAGED_IDENTITY_CLIENT_ID</c>) or a password (<c>DATABASE_PASSWORD</c>). <c>DATABASE_URL</c> names the shared data
/// database, and <c>CONTROL_DATABASE_URL</c> names the control database on the same server with the same runtime role.
/// </summary>
internal sealed partial record ProductionSettings(
	DatabaseTarget Database,
	DatabaseTarget ControlDatabase,
	string? DatabaseManagedIdentityClientId,
	DatabasePassword? DatabasePassword,
	string EntraTenantId,
	string EntraClientId,
	DatabaseSetupConfiguration? Setup,
	IPAddress Host,
	int Port,
	TimeSpan ShutdownTimeout)
{
	public const string DatabaseUrlVariable = "DATABASE_URL";
	public const string ControlDatabaseUrlVariable = "CONTROL_DATABASE_URL";
	public const string ManagedIdentityVariable = "DATABASE_MANAGED_IDENTITY_CLIENT_ID";
	public const string PasswordVariable = "DATABASE_PASSWORD";
	public const string SetupPasswordVariable = "DATABASE_SETUP_PASSWORD";
	public const string MigrationPasswordVariable = "DATABASE_MIGRATION_PASSWORD";
	public const string TenantVariable = "ENTRA_TENANT_ID";
	public const string ClientVariable = "ENTRA_CLIENT_ID";
	public const string SetupVariable = "DATABASE_SETUP_CONFIG";
	public const string HostVariable = "HOST";
	public const string PortVariable = "PORT";
	public const string ShutdownVariable = "SHUTDOWN_TIMEOUT_MS";

	public const int DefaultPort = 8080;
	public const int DefaultShutdownTimeoutMs = 10_000;
	public const int MaximumShutdownTimeoutMs = 30_000;

	/// <summary>The login of the API itself.</summary>
	public DatabaseIdentity RuntimeLogin => new(DatabaseManagedIdentityClientId, null, Database.Username, DatabasePassword);

	/// <exception cref="ProductionSettingsException">A setting is missing or wrong.</exception>
	public static ProductionSettings Parse(Func<string, string?> getEnvironmentVariable)
	{
		ArgumentNullException.ThrowIfNull(getEnvironmentVariable);

		var password = getEnvironmentVariable(PasswordVariable) is { } passwordText ? RequirePassword(passwordText, PasswordVariable) : null;
		var managedIdentityText = getEnvironmentVariable(ManagedIdentityVariable);
		var passwordMode = password is not null || managedIdentityText is null;
		var database = ParseDatabaseUrl(getEnvironmentVariable(DatabaseUrlVariable), DatabaseUrlVariable, passwordMode);
		var controlDatabase = ParseDatabaseUrl(getEnvironmentVariable(ControlDatabaseUrlVariable), ControlDatabaseUrlVariable, passwordMode);
		if (password is not null && managedIdentityText is not null
			// Only a password login accepts another sslmode, so the password is the setting that is missing.
			|| password is null && managedIdentityText is null && (database.SslMode != SslMode.VerifyFull || controlDatabase.SslMode != SslMode.VerifyFull))
		{
			throw new ProductionSettingsException(PasswordVariable);
		}

		// One server and one runtime login serve every database of the deployment.
		if (!string.Equals(controlDatabase.Host, database.Host, StringComparison.OrdinalIgnoreCase)
			|| controlDatabase.Port != database.Port
			|| controlDatabase.Username != database.Username
			|| controlDatabase.Database == database.Database)
		{
			throw new ProductionSettingsException(ControlDatabaseUrlVariable);
		}

		var managedIdentity = password is null ? RequireIdentifier(managedIdentityText, ManagedIdentityVariable) : null;
		var tenantId = RequireIdentifier(getEnvironmentVariable(TenantVariable), TenantVariable);
		var clientId = RequireIdentifier(getEnvironmentVariable(ClientVariable), ClientVariable);

		var hostText = getEnvironmentVariable(HostVariable) ?? "0.0.0.0";
		var host = hostText == "localhost"
			? IPAddress.Loopback
			: IPAddress.TryParse(hostText, out var address) && !hostText.Contains('%', StringComparison.Ordinal) ? address : throw new ProductionSettingsException(HostVariable);

		var port = ParseNumber(getEnvironmentVariable(PortVariable), DefaultPort, 0, 65535, PortVariable);
		var shutdown = ParseNumber(getEnvironmentVariable(ShutdownVariable), DefaultShutdownTimeoutMs, 1, MaximumShutdownTimeoutMs, ShutdownVariable);

		var setup = getEnvironmentVariable(SetupVariable) is { } setupText
			? ParseSetup(setupText, database, controlDatabase.Database, managedIdentity, getEnvironmentVariable)
			: null;
		return new ProductionSettings(database, controlDatabase, managedIdentity, password, tenantId, clientId, setup, host, port, TimeSpan.FromMilliseconds(shutdown));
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

	private static DatabasePassword RequirePassword(string text, string setting) =>
		text.Length > 0 && !text.Contains('\0', StringComparison.Ordinal) ? new DatabasePassword(text) : throw new ProductionSettingsException(setting);

	/// <summary>
	/// A passwordless URL of a PostgreSQL server with a user name (the setup URL has none, because each setup identity gives its own), a database, and exactly one option, <c>sslmode</c>. A managed
	/// identity accepts <c>verify-full</c> only. A password login also accepts <c>require</c> and <c>disable</c>, for a server on a private network.
	/// The managed identity token or the password setting is the only password, so a URL with a password is an error.
	/// </summary>
	internal static DatabaseTarget ParseDatabaseUrl(string? text, string setting, bool passwordMode, bool withUser = true)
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

		SslMode sslMode = uri.Query switch
		{
			"?sslmode=verify-full" => SslMode.VerifyFull,
			"?sslmode=require" when passwordMode => SslMode.Require,
			"?sslmode=disable" when passwordMode => SslMode.Disable,
			_ => throw new ProductionSettingsException(setting),
		};

		var username = Uri.UnescapeDataString(uri.UserInfo);
		var database = Uri.UnescapeDataString(uri.AbsolutePath[1..]);
		if ((withUser && username.Length == 0) || database.Length == 0)
		{
			throw new ProductionSettingsException(setting);
		}

		return new DatabaseTarget(uri.IdnHost, uri.Port < 0 ? 5432 : uri.Port, database, username, sslMode);
	}

	/// <summary>
	/// The setup configuration. <paramref name="runtimeClientId"/> is null in password mode. A password of the setup or migration identity is its
	/// <c>password</c> field or its environment variable; the runtime identity has <c>DATABASE_PASSWORD</c>. Both may be set only when they agree.
	/// </summary>
	private static DatabaseSetupConfiguration ParseSetup(
		string text, DatabaseTarget runtimeTarget, string controlDatabaseName, string? runtimeClientId, Func<string, string?> getEnvironmentVariable)
	{
		var passwordMode = runtimeClientId is null;
		try
		{
			using var document = JsonDocument.Parse(text);
			var root = document.RootElement;
			if (root.ValueKind != JsonValueKind.Object)
			{
				throw new ProductionSettingsException(SetupVariable);
			}

			var identities = Property(root, "identities");
			var setup = ReadIdentity(identities, "setup", allowHyphen: true, SetupPasswordVariable);
			var runtime = ReadIdentity(identities, "runtime", allowHyphen: false, PasswordVariable);
			var migration = ReadIdentity(identities, "migration", allowHyphen: false, MigrationPasswordVariable);
			var owner = Text(root, "owner_role");
			// The tenant and the identity IDs belong to managed identities only.
			var tenantId = passwordMode ? null : Text(root, "tenant_id");
			var target = ParseDatabaseUrl(Text(root, "database_url"), SetupVariable, passwordMode, withUser: false);

			var identityList = new[] { setup, runtime, migration };
			// Each identity proves itself on its own: a shared secret would let one role sign in as another.
			var distinctProofs = passwordMode
				? identityList.Select(identity => identity.Password).Distinct().Count() == 3
				: Identifier().IsMatch(tenantId!)
					&& identityList.All(identity => Identifier().IsMatch(identity.ClientId!) && Identifier().IsMatch(identity.PrincipalId!))
					&& identityList.Select(identity => identity.ClientId!.ToUpperInvariant()).Distinct().Count() == 3
					&& identityList.Select(identity => identity.PrincipalId!.ToUpperInvariant()).Distinct().Count() == 3;
			if (!distinctProofs
				|| !RoleName().IsMatch(owner) || owner.StartsWith("pg_", StringComparison.Ordinal)
				|| identityList.Any(identity => identity.Role.StartsWith("pg_", StringComparison.Ordinal))
				|| identityList.Select(identity => identity.Role).Append(owner).Distinct(StringComparer.Ordinal).Count() != 4
				// The setup grants the runtime role to the runtime identity. The API must connect as exactly that role and identity,
				// to the database that the setup prepares, or it would serve with an identity that setup never granted.
				|| target.Host != runtimeTarget.Host || target.Port != runtimeTarget.Port || target.Database != runtimeTarget.Database
				|| runtimeTarget.Username != runtime.Role
				|| !string.Equals(runtime.ClientId, runtimeClientId, StringComparison.OrdinalIgnoreCase))
			{
				throw new ProductionSettingsException(SetupVariable);
			}

			return new DatabaseSetupConfiguration(target, controlDatabaseName, tenantId, owner, setup, runtime, migration);
		}
		catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException)
		{
			throw new ProductionSettingsException(SetupVariable);
		}

		static JsonElement Property(JsonElement element, string name) =>
			element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : throw new KeyNotFoundException(name);

		static string Text(JsonElement element, string name) =>
			Property(element, name) is { ValueKind: JsonValueKind.String } value ? value.GetString()! : throw new KeyNotFoundException(name);

		DatabaseIdentity ReadIdentity(JsonElement identities, string kind, bool allowHyphen, string passwordVariable)
		{
			var element = Property(identities, kind);
			var role = Text(element, "role");
			if (!(allowHyphen ? SetupRoleName() : RoleName()).IsMatch(role))
			{
				throw new KeyNotFoundException(kind);
			}

			return passwordMode
				? new DatabaseIdentity(null, null, role, ReadPassword(element, passwordVariable))
				: new DatabaseIdentity(Text(element, "client_id"), Text(element, "principal_id"), role);
		}

		DatabasePassword ReadPassword(JsonElement identity, string variable)
		{
			var fromEnvironment = getEnvironmentVariable(variable) is { } value ? RequirePassword(value, variable) : null;
			if (!identity.TryGetProperty("password", out _))
			{
				return fromEnvironment ?? throw new ProductionSettingsException(variable);
			}

			var fromConfiguration = RequirePassword(Text(identity, "password"), SetupVariable);
			return fromEnvironment is null || fromEnvironment == fromConfiguration ? fromConfiguration : throw new ProductionSettingsException(SetupVariable);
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
