using System.CommandLine;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using AgentWayfinder.Core.Planning;
using AgentWayfinder.Core.Storage;

namespace AgentWayfinder.Cli.Infrastructure;

internal enum CliFormat
{
	Text,
	Json,
}

internal enum CliErrorKind
{
	InvalidArgument,
	IndexUnavailable,
	Runtime,
}

internal sealed class CliCommandException : Exception
{
	public CliCommandException()
	{
		Kind = CliErrorKind.Runtime;
	}

	public CliCommandException(string message)
		: base(message)
	{
		Kind = CliErrorKind.Runtime;
	}

	public CliCommandException(string message, Exception innerException)
		: base(message, innerException)
	{
		Kind = CliErrorKind.Runtime;
	}

	public CliCommandException(CliErrorKind kind, string message)
		: base(message)
	{
		Kind = kind;
	}

	public CliCommandException(CliErrorKind kind, string message, Exception innerException)
		: base(message, innerException)
	{
		Kind = kind;
	}

	public CliErrorKind Kind { get; }
}

internal sealed record CliIo(TextWriter Out, TextWriter Error, TextReader In)
{
	public static CliIo Resolve(ParseResult parseResult, CliIo? explicitIo)
	{
		if (explicitIo is not null)
		{
			return explicitIo;
		}
		var config = parseResult.InvocationConfiguration;
		return new CliIo(config.Output, config.Error, Console.In);
	}
}

public sealed record CliSnapshotEnvelope<T>(
	ulong GraphVersion,
	string PublishedAt,
	T Result);

public sealed record CliResultEnvelope<T>(T Result);

internal static class CliOutput
{
	public static CliFormat ParseFormat(string? value)
	{
		if (string.IsNullOrWhiteSpace(value) ||
			string.Equals(value, "text", StringComparison.OrdinalIgnoreCase))
		{
			return CliFormat.Text;
		}
		if (string.Equals(value, "json", StringComparison.OrdinalIgnoreCase))
		{
			return CliFormat.Json;
		}
		throw new CliCommandException(
			CliErrorKind.InvalidArgument,
			$"unsupported output format \"{value}\"; expected text or json");
	}

	public static int ExitCode(Exception? exception)
	{
		if (exception is null)
		{
			return 0;
		}
		if (exception is CliCommandException commandException)
		{
			return commandException.Kind == CliErrorKind.InvalidArgument ? 2 : 1;
		}
		if (exception is ArgumentException or FormatException)
		{
			return 2;
		}
		if (exception is StorageException { ErrorCode: StorageErrorCode.InvalidRequest })
		{
			return 2;
		}
		return 1;
	}

	public static int WriteError(TextWriter errorWriter, Exception exception, string? workspaceForMissingIndex = null)
	{
		ArgumentNullException.ThrowIfNull(errorWriter);
		ArgumentNullException.ThrowIfNull(exception);

		if (exception is StorageException { ErrorCode: StorageErrorCode.WorkspaceNotFound } &&
			!string.IsNullOrEmpty(workspaceForMissingIndex))
		{
			return WriteIndexUnavailable(errorWriter, workspaceForMissingIndex);
		}

		var message = exception switch
		{
			PlannerException plannerException => plannerException.Message,
			_ => exception.Message,
		};

		errorWriter.WriteLine($"error: {message}");
		return ExitCode(exception);
	}

	public static int WriteInvalidArgument(TextWriter errorWriter, string message)
	{
		ArgumentNullException.ThrowIfNull(errorWriter);
		errorWriter.WriteLine($"error: {message}");
		return 2;
	}

	public static int WriteIndexUnavailable(TextWriter errorWriter, string workspaceRoot)
	{
		ArgumentNullException.ThrowIfNull(errorWriter);
		errorWriter.WriteLine($"error: no published graph is available for workspace \"{workspaceRoot}\"");
		return 1;
	}

	public static string FormatTimestamp(DateTimeOffset timestamp) =>
		timestamp.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

	public static void RenderSnapshot<T>(
		TextWriter writer,
		Snapshot snapshot,
		string text,
		T data,
		JsonTypeInfo<CliSnapshotEnvelope<T>> jsonTypeInfo,
		CliFormat format)
	{
		ArgumentNullException.ThrowIfNull(writer);
		ArgumentNullException.ThrowIfNull(jsonTypeInfo);

		var publishedAt = FormatTimestamp(snapshot.PublishedAt);
		switch (format)
		{
			case CliFormat.Text:
				writer.WriteLine(string.Create(
					CultureInfo.InvariantCulture,
					$"Graph version: {snapshot.Version}"));
				writer.WriteLine($"Published at: {publishedAt}");
				writer.WriteLine();
				writer.WriteLine(text);
				break;
			case CliFormat.Json:
				var envelope = new CliSnapshotEnvelope<T>(snapshot.Version, publishedAt, data);
				writer.WriteLine(JsonSerializer.Serialize(envelope, jsonTypeInfo));
				break;
			default:
				throw new CliCommandException(
					CliErrorKind.InvalidArgument,
					$"unsupported output format \"{format}\"");
		}
	}

	public static void Render<T>(
		TextWriter writer,
		string text,
		T data,
		JsonTypeInfo<CliResultEnvelope<T>> jsonTypeInfo,
		CliFormat format)
	{
		ArgumentNullException.ThrowIfNull(writer);
		ArgumentNullException.ThrowIfNull(jsonTypeInfo);

		switch (format)
		{
			case CliFormat.Text:
				writer.WriteLine(text);
				break;
			case CliFormat.Json:
				var envelope = new CliResultEnvelope<T>(data);
				writer.WriteLine(JsonSerializer.Serialize(envelope, jsonTypeInfo));
				break;
			default:
				throw new CliCommandException(
					CliErrorKind.InvalidArgument,
					$"unsupported output format \"{format}\"");
		}
	}

	public static Option<string?> CreateDatabaseOption() =>
		new("--database", "--db")
		{
			Description = "Path to the SQLite graph database",
		};

	public static Option<string> CreateFormatOption() =>
		new("--format")
		{
			Description = "Output format (text or json)",
			DefaultValueFactory = _ => "text",
		};

	public static Option<string> CreateWorkspaceOption() =>
		new("--workspace", "--path")
		{
			Description = "Workspace directory owning the published graph",
			DefaultValueFactory = _ => Directory.GetCurrentDirectory(),
		};
}
