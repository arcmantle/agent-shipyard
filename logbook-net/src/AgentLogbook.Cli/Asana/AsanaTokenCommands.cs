using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Entities;
using AgentLogbook.Core.Asana;
using AgentLogbook.Core.ShipyardData;

namespace AgentLogbook.Cli.Asana;

internal sealed record AsanaTokenOutput(
	string Command,
	bool Configured,
	string Source,
	bool EnvironmentConfigured,
	bool LocalFileConfigured,
	string LocalFilePath);

internal sealed record AsanaTokenClearOutput(
	string Command,
	bool Cleared,
	bool Configured,
	string Source,
	bool EnvironmentConfigured,
	bool LocalFileConfigured,
	string LocalFilePath);

/// <summary>The help text of the Asana token commands: asana token set, asana token status, and asana token clear.</summary>
internal static class AsanaTokenSpecs
{
	public static CommandSpec Set { get; } = new(
		"asana token set",
		"Save the local Asana Personal Access Token credential file.",
		[
			"alog asana token set --token <token>",
			"alog asana token set --stdin",
		],
		Options:
		[
			new OptionSpec("--token <token>", "The Asana Personal Access Token to save locally."),
			new OptionSpec("--stdin", "Read the Asana Personal Access Token from standard input."),
		],
		Examples:
		[
			"alog asana token set --token <token>",
			"printf '%s\\n' \"$TOKEN\" | alog asana token set --stdin",
		],
		Notes:
		[
			"The token is stored only in asana-credentials.json in the Logbook folder of the Shipyard data folder, never in PostgreSQL, tracker bodies, or Git.",
			"ASANA_ACCESS_TOKEN always overrides the local credential file when both are set.",
		],
		Output: new OutputSpec(
			Human: ["Confirmation that the local token file was saved without printing the secret"],
			Json: ["command", "configured", "source", "environmentConfigured", "localFileConfigured", "localFilePath"]));

	public static CommandSpec Status { get; } = new(
		"asana token status",
		"Show whether an Asana Personal Access Token is configured and which source is active.",
		["alog asana token status"],
		Examples: ["alog asana token status", "alog asana token status --json"],
		Notes:
		[
			"Resolution checks ASANA_ACCESS_TOKEN first and falls back to the local credential file in the Shipyard data folder.",
			"Secret token values are never printed.",
		],
		Output: new OutputSpec(
			Human: ["Active token configuration status and source without printing the secret"],
			Json: ["command", "configured", "source", "environmentConfigured", "localFileConfigured", "localFilePath"]));

	public static CommandSpec Clear { get; } = new(
		"asana token clear",
		"Remove the local Asana Personal Access Token credential file.",
		["alog asana token clear"],
		Examples: ["alog asana token clear", "alog asana token clear --json"],
		Notes:
		[
			"Removes only the local credential file under the Shipyard data folder. Does not modify ASANA_ACCESS_TOKEN.",
		],
		Output: new OutputSpec(
			Human: ["Confirmation that the local token file was removed or was already absent"],
			Json: ["command", "cleared", "configured", "source", "environmentConfigured", "localFileConfigured", "localFilePath"]));
}

internal abstract class AsanaTokenCommand : EntityCommand
{
	protected static LocalAsanaCredentialProvider OpenProvider(CliInvocation invocation)
	{
		var runtime = invocation.Runtime;
		var folder = ShipyardLogbookFolder.Resolve(
			runtime.GetEnvironmentVariable,
			Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
		return new LocalAsanaCredentialProvider(folder, runtime.GetEnvironmentVariable);
	}

	protected static string SourceJson(AsanaCredentialSource source) => source switch
	{
		AsanaCredentialSource.Environment => "environment",
		AsanaCredentialSource.LocalFile => "localFile",
		_ => "none",
	};

	protected static string SourceHuman(AsanaCredentialSource source) => source switch
	{
		AsanaCredentialSource.Environment => "environment",
		AsanaCredentialSource.LocalFile => "local file",
		_ => "none",
	};

	protected static AsanaTokenOutput ToOutput(string command, AsanaCredentialStatus status) => new(
		command,
		status.Configured,
		SourceJson(status.Source),
		status.EnvironmentConfigured,
		status.LocalFileConfigured,
		status.LocalFilePath);
}

internal sealed class AsanaTokenSetCommand : AsanaTokenCommand
{
	public override CommandSpec Spec => AsanaTokenSpecs.Set;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var tokenOption = Option(invocation, "--token");
		var readStdin = invocation.Parse.GetValue<bool>("--stdin");

		if (tokenOption is not null && readStdin)
		{
			throw new CommandInputException("Give either --token <token> or --stdin, not both.");
		}

		if (tokenOption is null && !readStdin)
		{
			throw new CommandInputException("Give --token <token> or --stdin. Usage: alog asana token set --token <token>");
		}

		var token = readStdin
			? await (invocation.Runtime.Stdin ?? Console.In).ReadToEndAsync(cancellationToken)
			: tokenOption!;

		var provider = OpenProvider(invocation);
		await provider.SetLocalTokenAsync(token, cancellationToken);
		var status = await provider.GetStatusAsync(cancellationToken);

		var lines = new List<string>
		{
			$"Saved local Asana token to {status.LocalFilePath}.",
		};
		if (status.Source == AsanaCredentialSource.Environment)
		{
			lines.Add($"Note: {LocalAsanaCredentialProvider.EnvironmentVariableName} is currently set and overrides the local credential file.");
		}

		PrintInline(invocation, ToOutput("asana-token-set", status), string.Join('\n', lines));
		return 0;
	}
}

internal sealed class AsanaTokenStatusCommand : AsanaTokenCommand
{
	public override CommandSpec Spec => AsanaTokenSpecs.Status;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var status = await OpenProvider(invocation).GetStatusAsync(cancellationToken);
		var lines = new List<string>
		{
			status.Configured
				? $"Asana token: configured (source: {SourceHuman(status.Source)})"
				: "Asana token: not configured",
			$"{LocalAsanaCredentialProvider.EnvironmentVariableName}: {(status.EnvironmentConfigured ? "set" : "not set")}",
			$"Local credential file: {(status.LocalFileConfigured ? "configured" : "not configured")} ({status.LocalFilePath})",
		};
		if (!status.Configured)
		{
			lines.Add($"Set {LocalAsanaCredentialProvider.EnvironmentVariableName} or run: alog asana token set --token <token>");
		}

		PrintInline(invocation, ToOutput("asana-token-status", status), string.Join('\n', lines));
		return 0;
	}
}

internal sealed class AsanaTokenClearCommand : AsanaTokenCommand
{
	public override CommandSpec Spec => AsanaTokenSpecs.Clear;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var provider = OpenProvider(invocation);
		var cleared = await provider.ClearLocalTokenAsync(cancellationToken);
		var status = await provider.GetStatusAsync(cancellationToken);

		var lines = new List<string>
		{
			cleared
				? $"Cleared local Asana token at {status.LocalFilePath}."
				: $"No local Asana token file found at {status.LocalFilePath}.",
		};
		if (status.EnvironmentConfigured)
		{
			lines.Add($"Note: {LocalAsanaCredentialProvider.EnvironmentVariableName} is still set in the environment.");
		}

		var payload = new AsanaTokenClearOutput(
			"asana-token-clear",
			cleared,
			status.Configured,
			SourceJson(status.Source),
			status.EnvironmentConfigured,
			status.LocalFileConfigured,
			status.LocalFilePath);

		PrintInline(invocation, payload, string.Join('\n', lines));
		return 0;
	}
}
