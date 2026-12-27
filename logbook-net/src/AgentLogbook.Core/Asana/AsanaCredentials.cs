using System.Text.Json;
using System.Text.Json.Serialization;
using AgentLogbook.Core.ShipyardData;

namespace AgentLogbook.Core.Asana;

/// <summary>Raised when an Asana credential is missing, invalid, or cannot be read or written.</summary>
public sealed class AsanaCredentialException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Which source supplies the active Asana Personal Access Token.</summary>
public enum AsanaCredentialSource
{
	None,
	Environment,
	LocalFile,

	/// <summary>A hosted request brought the token of its user in <see cref="Rpc.RpcWire.AsanaAccessTokenHeader"/>.</summary>
	RequestHeader,
}

/// <summary>Non-secret status of Asana credential resolution.</summary>
public sealed record AsanaCredentialStatus(
	bool Configured,
	AsanaCredentialSource Source,
	bool EnvironmentConfigured,
	bool LocalFileConfigured,
	string LocalFilePath);

/// <summary>Resolves the Asana Personal Access Token for direct Asana REST API calls.</summary>
public interface IAsanaCredentialProvider
{
	/// <summary>Returns the configured Asana Personal Access Token, or throws <see cref="AsanaCredentialException"/> when none is configured.</summary>
	Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default);

	/// <summary>Returns the current non-secret configuration status.</summary>
	Task<AsanaCredentialStatus> GetStatusAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Resolves the Asana Personal Access Token from <see cref="EnvironmentVariableName"/> first,
/// falling back to a local user credential file under <see cref="ShipyardLogbookFolder"/>.
/// Tokens are never stored in PostgreSQL, tracker bodies, or Git-tracked files.
/// </summary>
public sealed partial class LocalAsanaCredentialProvider(
	ShipyardLogbookFolder folder,
	Func<string, string?>? getEnvironmentVariable = null) : IAsanaCredentialProvider
{
	public const string EnvironmentVariableName = "ASANA_ACCESS_TOKEN";

	private readonly Func<string, string?> _getEnvironmentVariable = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;

	public string CredentialsFilePath => folder.AsanaCredentialsFile;

	public async Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default)
	{
		var fromEnvironment = ReadEnvironmentToken();
		if (fromEnvironment is not null)
		{
			return fromEnvironment;
		}

		var fromFile = await ReadLocalFileTokenAsync(cancellationToken);
		if (fromFile is not null)
		{
			return fromFile;
		}

		throw new AsanaCredentialException(
			$"No Asana Personal Access Token is configured. Set the {EnvironmentVariableName} environment variable or run `alog asana token set --token <token>` (or `--stdin`) to store it in {CredentialsFilePath}.");
	}

	public async Task<AsanaCredentialStatus> GetStatusAsync(CancellationToken cancellationToken = default)
	{
		var environmentConfigured = ReadEnvironmentToken() is not null;
		var localFileConfigured = await ReadLocalFileTokenAsync(cancellationToken) is not null;
		var source = environmentConfigured
			? AsanaCredentialSource.Environment
			: localFileConfigured
				? AsanaCredentialSource.LocalFile
				: AsanaCredentialSource.None;

		return new AsanaCredentialStatus(
			Configured: source != AsanaCredentialSource.None,
			Source: source,
			EnvironmentConfigured: environmentConfigured,
			LocalFileConfigured: localFileConfigured,
			LocalFilePath: CredentialsFilePath);
	}

	/// <summary>Writes the Personal Access Token to the local credential file under the Shipyard data directory.</summary>
	public async Task SetLocalTokenAsync(string token, CancellationToken cancellationToken = default)
	{
		var normalized = NormalizeToken(token);
		var temporary = Path.Combine(folder.Path, $"{ShipyardLogbookFolder.AsanaCredentialsFileName}.{Guid.NewGuid():N}.tmp");
		try
		{
			folder.EnsureExists();
			var json = JsonSerializer.Serialize(new CredentialsDocument(normalized), AsanaCredentialJsonContext.Default.CredentialsDocument);
			await WriteRestrictedFileAsync(temporary, json, cancellationToken);
			File.Move(temporary, CredentialsFilePath, overwrite: true);
			RestrictFilePermissions(CredentialsFilePath);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw new AsanaCredentialException($"The Asana credential file {CredentialsFilePath} cannot be written: {exception.Message}", exception);
		}
		finally
		{
			TryDelete(temporary);
		}
	}

	/// <summary>Removes the local credential file if present. Returns <see langword="true"/> when a file was deleted.</summary>
	public Task<bool> ClearLocalTokenAsync(CancellationToken cancellationToken = default)
	{
		cancellationToken.ThrowIfCancellationRequested();
		if (!File.Exists(CredentialsFilePath))
		{
			return Task.FromResult(false);
		}

		try
		{
			File.Delete(CredentialsFilePath);
			return Task.FromResult(true);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw new AsanaCredentialException($"The Asana credential file {CredentialsFilePath} cannot be deleted: {exception.Message}", exception);
		}
	}

	private string? ReadEnvironmentToken()
	{
		var raw = _getEnvironmentVariable(EnvironmentVariableName);
		return string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();
	}

	private async Task<string?> ReadLocalFileTokenAsync(CancellationToken cancellationToken)
	{
		if (!File.Exists(CredentialsFilePath))
		{
			return null;
		}

		string text;
		try
		{
			text = await File.ReadAllTextAsync(CredentialsFilePath, cancellationToken);
		}
		catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
		{
			return null;
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw new AsanaCredentialException($"The Asana credential file {CredentialsFilePath} cannot be read: {exception.Message}", exception);
		}

		CredentialsDocument? document;
		try
		{
			document = JsonSerializer.Deserialize(text, AsanaCredentialJsonContext.Default.CredentialsDocument);
		}
		catch (JsonException exception)
		{
			throw new AsanaCredentialException(
				$"The Asana credential file {CredentialsFilePath} is not valid JSON. Fix it or run `alog asana token clear`.",
				exception);
		}

		if (document is null)
		{
			throw new AsanaCredentialException(
				$"The Asana credential file {CredentialsFilePath} is not valid. Fix it or run `alog asana token clear`.");
		}

		if (string.IsNullOrWhiteSpace(document.AccessToken))
		{
			return null;
		}

		return document.AccessToken.Trim();
	}

	private static string NormalizeToken(string? token)
	{
		if (string.IsNullOrWhiteSpace(token))
		{
			throw new AsanaCredentialException("The Asana Personal Access Token cannot be empty.");
		}

		var trimmed = token.Trim();
		if (trimmed.Any(char.IsControl))
		{
			throw new AsanaCredentialException("The Asana Personal Access Token contains control characters and is not valid.");
		}

		return trimmed;
	}

	private static async Task WriteRestrictedFileAsync(string path, string content, CancellationToken cancellationToken)
	{
		var options = new FileStreamOptions
		{
			Mode = FileMode.CreateNew,
			Access = FileAccess.Write,
			Share = FileShare.None,
		};
		if (!OperatingSystem.IsWindows())
		{
			options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
		}

		await using var stream = new FileStream(path, options);
		await using var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
		await writer.WriteAsync(content.AsMemory(), cancellationToken);
		await writer.FlushAsync(cancellationToken);
	}

	private static void RestrictFilePermissions(string path)
	{
		if (!OperatingSystem.IsWindows())
		{
			File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
		}
	}

	private static void TryDelete(string path)
	{
		try
		{
			if (File.Exists(path))
			{
				File.Delete(path);
			}
		}
		catch (IOException)
		{
		}
		catch (UnauthorizedAccessException)
		{
		}
	}

	private sealed record CredentialsDocument(string? AccessToken);

	[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
	[JsonSerializable(typeof(CredentialsDocument))]
	private sealed partial class AsanaCredentialJsonContext : JsonSerializerContext;
}
