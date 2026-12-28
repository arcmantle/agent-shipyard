using AgentLogbook.Storage.ControlDatabase;

namespace AgentLogbook.ProductionApi.Tenants;

/// <summary>A <c>tenant</c> command of the operator, as the arguments of the executable give it.</summary>
internal abstract record TenantCommand
{
	/// <summary>The first argument of every tenant command.</summary>
	public const string Verb = "tenant";

	public const string Usage = """
		Usage:
		  tenant create-dedicated <slug> --name <display name> (--admin <email or UPN> | --admin-oid <object ID>) [--database <name>]
		  tenant purge <slug or ID> [--confirm <slug>]
		""";

	/// <summary>The command of <paramref name="arguments"/>, or null when they do not follow <see cref="Usage"/>.</summary>
	public static TenantCommand? Parse(IReadOnlyList<string> arguments)
	{
		if (arguments is not [Verb, var action, var target, ..] || IsOption(target))
		{
			return null;
		}

		var options = new Dictionary<string, string>(StringComparer.Ordinal);
		for (var index = 3; index < arguments.Count; index += 2)
		{
			if (index + 1 == arguments.Count || IsOption(arguments[index + 1]) || string.IsNullOrWhiteSpace(arguments[index + 1])
				|| !options.TryAdd(arguments[index], arguments[index + 1]))
			{
				return null;
			}
		}

		TenantCommand? command = action switch
		{
			"create-dedicated" => ParseCreate(target, options),
			"purge" => new PurgeTenantCommand(target, Take(options, "--confirm")),
			_ => null,
		};
		// An option that the command did not take is a mistake, not something to skip.
		return options.Count == 0 ? command : null;
	}

	private static CreateDedicatedTenantCommand? ParseCreate(string slug, Dictionary<string, string> options)
	{
		var name = Take(options, "--name");
		var database = Take(options, "--database");
		var admin = (Take(options, "--admin"), Take(options, "--admin-oid")) switch
		{
			({ } login, null) => new MemberSelector(MemberKey.EmailOrUpn, login),
			(null, { } objectId) => new MemberSelector(MemberKey.ObjectId, objectId),
			_ => null,
		};
		return name is null || admin is null ? null : new CreateDedicatedTenantCommand(new NewTenant(slug, name, admin), database);
	}

	private static string? Take(Dictionary<string, string> options, string name) => options.Remove(name, out var value) ? value : null;

	private static bool IsOption(string argument) => argument.StartsWith("--", StringComparison.Ordinal);
}

/// <summary>Creates, migrates and registers a dedicated tenant database.</summary>
/// <param name="Database">The database, or null for the default name of the slug.</param>
internal sealed record CreateDedicatedTenantCommand(NewTenant Tenant, string? Database) : TenantCommand;

/// <summary>Removes an archived tenant and its data for good.</summary>
/// <param name="Tenant">The slug or ID of the tenant.</param>
/// <param name="Confirm">The slug that the operator typed to confirm, or null.</param>
internal sealed record PurgeTenantCommand(string Tenant, string? Confirm) : TenantCommand;
