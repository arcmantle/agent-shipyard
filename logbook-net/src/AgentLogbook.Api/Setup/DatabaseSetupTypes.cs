using Npgsql;

namespace AgentLogbook.Api.Setup;

/// <summary>The database setup did not complete. The message names the failed stage and never contains a setting value or a token.</summary>
public sealed class DatabaseSetupException(string message, Exception? innerException = null) : Exception(message, innerException);

/// <summary>The password of a database connection: an access token of a user-assigned managed identity.</summary>
internal interface IDatabaseTokenProvider
{
	/// <summary>A token for the identity with <paramref name="managedIdentityClientId"/>. The caller never stores it; each new physical connection asks again.</summary>
	ValueTask<string> GetTokenAsync(string managedIdentityClientId, CancellationToken cancellationToken);
}

/// <summary>Where and as which role the API connects to the database. The password is never part of it.</summary>
internal sealed record DatabaseTarget(string Host, int Port, string Database, string Username, SslMode SslMode = SslMode.VerifyFull);

/// <summary>A database password of a password-authenticated deployment. Its text form never shows the value.</summary>
internal sealed record DatabasePassword(string Value)
{
	public override string ToString() => "[redacted]";
}

/// <summary>One database login: a managed identity (client and principal ID), or a role with a password.</summary>
internal sealed record DatabaseIdentity(string? ClientId, string? PrincipalId, string Role, DatabasePassword? Password = null);

/// <summary>The two-database setup configuration: the three identities and the schema owner that startup setup uses.</summary>
/// <param name="Target">The shared data database, as the setup and migration identities reach it.</param>
/// <param name="ControlDatabaseName">The control database, on the same server.</param>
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

/// <summary>Runtime options for <see cref="DatabaseSetup"/>. Password-authenticated hosts only need <see cref="ToolVersion"/> and an optional <see cref="DatabaseSslMode"/>.</summary>
internal sealed class DatabaseSetupOptions
{
	/// <summary>Token provider for managed-identity logins. Not required when all identities use passwords.</summary>
	public IDatabaseTokenProvider? Tokens { get; init; }

	/// <summary>Overrides <see cref="DatabaseTarget.SslMode"/> when set (for example in tests against a local PostgreSQL server without TLS).</summary>
	public SslMode? DatabaseSslMode { get; init; }

	/// <summary>Registers the runtime and migration login roles. Null registers managed identities with Azure, or password roles with PostgreSQL.</summary>
	public IPrincipalRegistrar? Registrar { get; init; }

	/// <summary>The release version used when importing default instruction bundles.</summary>
	public string ToolVersion { get; init; } = "0.0.0";

	/// <summary>Optional instruction bundle factory for tests. Null uses <see cref="AgentLogbook.Instructions.EmbeddedInstructions.CreateBundle"/>.</summary>
	public Func<string, AgentLogbook.Instructions.InstructionBundle>? CreateBundle { get; init; }
}
