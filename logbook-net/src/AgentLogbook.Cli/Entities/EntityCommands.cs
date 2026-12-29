using AgentLogbook.Cli.Rendering;
using System.Text;
using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Metadata;
using AgentLogbook.Cli.Storage;

namespace AgentLogbook.Cli.Entities;

/// <summary>
/// The base of the commands that call the API host: sql and the tenant commands. Each one checks its arguments, then sends
/// RPC calls through <see cref="Client.HttpStore"/> and prints the result. A failure prints one line on stderr and exits with 1.
/// </summary>
internal abstract class EntityCommand : ICliCommand
{
	public abstract CommandSpec Spec { get; }

	public int Run(CliInvocation invocation) => RunAsync(invocation, CancellationToken.None).GetAwaiter().GetResult();

	protected abstract Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken);

	private async Task<int> RunAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		try
		{
			return await ExecuteAsync(invocation, cancellationToken);
		}
		catch (Exception exception) when (exception is CommandInputException || CliStore.IsReportable(exception))
		{
			return CliStore.Fail(invocation, Spec.Name, exception.Message);
		}
	}

	protected static string RequirePositional(CliInvocation invocation, string usage, int index = 0) =>
		invocation.Positionals.Count > index && invocation.Positionals[index].Length > 0
			? invocation.Positionals[index]
			: throw new CommandInputException($"Missing argument. Usage: {usage}");

	protected static string? Option(CliInvocation invocation, string name) => invocation.Parse.GetValue<string>(name);

	protected static string? TenantOption(CliInvocation invocation, string name = "--tenant")
	{
		var value = Option(invocation, name);
		CliStore.RejectLegacyDefaultTenant(value, name);
		return value;
	}

	/// <summary>Prints the result in the chat stream, with no result file. Export, import and the commands that write a record use it: a script reads their output (a new reference, a draft ID, a digest).</summary>
	protected static void PrintInline(CliInvocation invocation, object json, string text, bool keepNulls = false) =>
		HumanConsole.Emit(invocation.Runtime.Stdout, invocation.Json, () => CliJson.Serialize(json, invocation.Pretty, keepNulls), () => text);

	protected static void Print(CliInvocation invocation, object json, string text, bool keepNulls = false) =>
		HumanConsole.EmitResult(invocation, invocation.Parse.CommandResult.Command.Name, () => CliJson.Serialize(json, invocation.Pretty, keepNulls), () => text, (invocation.Positionals.Count > 0 ? invocation.Positionals[0] : null));
}

/// <summary>An argument or option that a command refuses before it calls the API host. The message is safe to show.</summary>
internal sealed class CommandInputException(string message) : Exception(message);

/// <summary>Reads the text of a file option: <c>--body-file</c> or <c>--input-file</c>.</summary>
internal static class BodyFile
{
	/// <summary>The markdown body: the file at <paramref name="path"/>, or standard input for <c>-</c>. Null when the option is not set.</summary>
	internal static async Task<string?> ReadAsync(string? path, string workingDirectory, CancellationToken cancellationToken, string flagName = "--body-file")
	{
		if (path is null)
		{
			return null;
		}

		try
		{
			if (path == "-")
			{
				using var stdin = Console.OpenStandardInput();
				using var buffer = new MemoryStream();
				await stdin.CopyToAsync(buffer, cancellationToken);
				return Utf8.GetString(buffer.ToArray());
			}

			return Utf8.GetString(await File.ReadAllBytesAsync(Path.GetFullPath(path, workingDirectory), cancellationToken));
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
		{
			throw new CommandInputException(path == "-"
				? $"Could not read {flagName} from stdin: {exception.Message}"
				: $"Could not read {flagName} {path}: {exception.Message}");
		}
	}

	// A byte order mark stays in the text.
	private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);
}
