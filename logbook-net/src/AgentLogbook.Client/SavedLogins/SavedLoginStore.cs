using System.Text.Json;
using System.Text.Json.Serialization;
using AgentLogbook.Core.ShipyardData;

namespace AgentLogbook.Client.SavedLogins;

/// <summary>
/// The saved logins of the user. The permanent <c>local login</c> is always first and needs no storage. A remote login is split in two parts:
/// the choice (names, service URLs, identities, expiry, and which login is active) is in <c>saved-logins.json</c> in the Logbook subfolder of the
/// Shipyard data folder, and the secrets (access token and refresh state) are in the credential store of the operating system, one entry for each login.
/// A user who never ran <c>auth login</c> has no file, and no command reads the credential store.
/// </summary>
public sealed partial class SavedLoginStore(ShipyardLogbookFolder folder, ICredentialStore credentials)
{
	public const string FileName = "saved-logins.json";
	public const string CredentialService = "agent-logbook-auth";
	public const string LockFileName = "saved-logins.lock";

	private const int FileVersion = 1;


	private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(120);

	private string FilePath => Path.Combine(folder.Path, FileName);

	/// <summary>
	/// Holds a lock of the operating system on <c>saved-logins.lock</c> while a change runs, so two processes (for example two token renewals, or a renewal
	/// and <c>auth logout</c>) never read the file, change it and write it at the same time. The system frees the lock when the process ends.
	/// </summary>
	private async Task<FileStream> AcquireLockAsync(CancellationToken cancellationToken)
	{
		try
		{
			folder.EnsureExists();
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw new SavedLoginException($"The saved login folder {folder.Path} cannot be created: {exception.Message}", exception);
		}

		var path = Path.Combine(folder.Path, LockFileName);
		var deadline = DateTime.UtcNow + LockTimeout;
		while (true)
		{
			try
			{
				return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
			{
				if (DateTime.UtcNow >= deadline)
				{
					throw new SavedLoginException($"Another process is changing the saved logins. Try again. ({exception.Message})", exception);
				}
			}

			await Task.Delay(TimeSpan.FromMilliseconds(25), cancellationToken);
		}
	}

	/// <summary>Every saved login without secrets, in switching order: <c>local</c> first, then the remote logins in creation order.</summary>
	public async Task<IReadOnlyList<SavedLoginView>> ListAsync(CancellationToken cancellationToken = default) =>
		[SavedLoginView.Local, .. (await ReadAsync(cancellationToken)).Logins.Select(login => login.ToView())];

	/// <summary>The one active saved login without secrets. A name that no saved login has means <c>local</c>.</summary>
	public async Task<SavedLoginView> GetActiveAsync(CancellationToken cancellationToken = default)
	{
		var file = await ReadAsync(cancellationToken);
		return file.Logins.FirstOrDefault(login => login.Name == file.ActiveName)?.ToView() ?? SavedLoginView.Local;
	}

	/// <summary>The active remote login with its secrets, or null when the active login is local.</summary>
	public async Task<RemoteSavedLogin?> LoadActiveRemoteAsync(CancellationToken cancellationToken = default)
	{
		var file = await ReadAsync(cancellationToken);
		var active = file.Logins.FirstOrDefault(login => login.Name == file.ActiveName);
		return active is null ? null : await LoadSecretsAsync(active, cancellationToken);
	}

	/// <summary>The named remote login with its secrets, or null when no saved remote login has that name.</summary>
	public async Task<RemoteSavedLogin?> LoadRemoteAsync(string name, CancellationToken cancellationToken = default)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(name);
		var file = await ReadAsync(cancellationToken);
		var match = file.Logins.FirstOrDefault(login => login.Name == name);
		return match is null ? null : await LoadSecretsAsync(match, cancellationToken);
	}

	/// <summary>Creates or refreshes a named remote login and makes it active. A refreshed login keeps its place in the switching order.</summary>
	public async Task SaveAsync(RemoteSavedLogin login, CancellationToken cancellationToken = default)
	{
		await using var changeLock = await AcquireLockAsync(cancellationToken);
		ArgumentNullException.ThrowIfNull(login);
		if (login.Name == SavedLoginView.LocalName)
		{
			throw new SavedLoginException($"Saved-login name \"{SavedLoginView.LocalName}\" is reserved.");
		}

		// The secrets come first: a failure then leaves the choice as it was, and an entry without a file row is only unused.
		var file = await ReadAsync(cancellationToken);
		await credentials.SetAsync(CredentialService, Account(login.Name), JsonSerializer.Serialize(new Secrets(login.AccessToken, login.EntraRefresh), SavedLoginJson.Default.Secrets), cancellationToken);

		var row = new StoredLogin(login.Name, login.ServiceUrl, login.TenantId, login.UserId, login.DisplayName, login.ExpiresAt);
		var index = file.Logins.FindIndex(existing => existing.Name == login.Name);
		if (index < 0)
		{
			file.Logins.Add(row);
		}
		else
		{
			file.Logins[index] = row;
		}

		file.ActiveName = login.Name;
		Write(file);
	}

	/// <summary>
	/// Stores a renewed token for a login that still exists. It keeps the active login and the order, and does nothing when the login was removed
	/// meanwhile, so a renewal never undoes <c>auth switch</c> or <c>auth logout</c> of another process.
	/// </summary>
	public async Task UpdateSecretsAsync(RemoteSavedLogin login, CancellationToken cancellationToken = default)
	{
		await using var changeLock = await AcquireLockAsync(cancellationToken);
		ArgumentNullException.ThrowIfNull(login);
		var file = await ReadAsync(cancellationToken);
		var index = file.Logins.FindIndex(existing => existing.Name == login.Name);
		if (index < 0)
		{
			return;
		}

		await credentials.SetAsync(CredentialService, Account(login.Name), JsonSerializer.Serialize(new Secrets(login.AccessToken, login.EntraRefresh), SavedLoginJson.Default.Secrets), cancellationToken);
		file.Logins[index] = file.Logins[index] with { ExpiresAt = login.ExpiresAt };
		Write(file);
	}

	/// <summary>Makes a saved login active.</summary>
	public async Task SetActiveAsync(string name, CancellationToken cancellationToken = default)
	{
		await using var changeLock = await AcquireLockAsync(cancellationToken);
		var file = await ReadAsync(cancellationToken);
		if (name != SavedLoginView.LocalName && !file.Logins.Any(login => login.Name == name))
		{
			throw new SavedLoginException($"No saved login named \"{name}\".");
		}

		file.ActiveName = name;
		Write(file);
	}

	/// <summary>Removes a remote login and its secrets. The active login becomes <c>local</c> when it was the removed one.</summary>
	public async Task RemoveAsync(string name, CancellationToken cancellationToken = default)
	{
		await using var changeLock = await AcquireLockAsync(cancellationToken);
		if (name == SavedLoginView.LocalName)
		{
			throw new SavedLoginException("The local saved login cannot be removed.");
		}

		var file = await ReadAsync(cancellationToken);
		if (!file.Logins.Any(login => login.Name == name))
		{
			throw new SavedLoginException($"No saved login named \"{name}\".");
		}

		file.Logins.RemoveAll(login => login.Name == name);
		if (file.ActiveName == name)
		{
			file.ActiveName = SavedLoginView.LocalName;
		}

		await credentials.DeleteAsync(CredentialService, Account(name), cancellationToken);
		Write(file);
	}

	private static string Account(string name) => $"login:{name}";

	private async Task<RemoteSavedLogin> LoadSecretsAsync(StoredLogin login, CancellationToken cancellationToken)
	{
		var text = await credentials.GetAsync(CredentialService, Account(login.Name), cancellationToken)
			?? throw MissingSecrets(login);
		Secrets? secrets;
		try
		{
			secrets = JsonSerializer.Deserialize(text, SavedLoginJson.Default.Secrets);
		}
		catch (JsonException)
		{
			throw MissingSecrets(login);
		}

		return secrets is { AccessToken.Length: > 0 }
			? new RemoteSavedLogin(login.Name, login.ServiceUrl, login.TenantId, login.UserId, login.DisplayName, secrets.AccessToken, login.ExpiresAt, secrets.EntraRefresh)
			: throw MissingSecrets(login);
	}

	private static SavedLoginException MissingSecrets(StoredLogin login) => new(
		$"Saved login \"{login.Name}\" has no usable credential in the operating-system credential store. Run \"alog auth login --name {login.Name} --url {login.ServiceUrl}\" to create it again.");

	private async Task<LoginFile> ReadAsync(CancellationToken cancellationToken)
	{
		string text;
		try
		{
			text = await File.ReadAllTextAsync(FilePath, cancellationToken);
		}
		catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
		{
			return new LoginFile { Version = FileVersion, ActiveName = SavedLoginView.LocalName };
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw new SavedLoginException($"The saved login file {FilePath} cannot be read: {exception.Message}", exception);
		}

		try
		{
			var file = JsonSerializer.Deserialize(text, SavedLoginJson.Default.LoginFile);
			if (file is { Version: FileVersion, ActiveName: not null, Logins: not null } && file.Logins.TrueForAll(login => login is not null))
			{
				return file;
			}
		}
		catch (JsonException)
		{
		}

		throw new SavedLoginException($"The saved login file {FilePath} is not valid. Fix it, or remove it to return to the local login.");
	}

	/// <summary>Replaces the file in one step, so a reader sees the old file or the new one.</summary>
	private void Write(LoginFile file)
	{
		folder.EnsureExists();
		var temporary = $"{FilePath}.{Guid.NewGuid():N}.tmp";
		try
		{
			File.WriteAllText(temporary, JsonSerializer.Serialize(file, SavedLoginJson.Default.LoginFile));
			File.Move(temporary, FilePath, overwrite: true);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			try
			{
				File.Delete(temporary);
			}
			catch (IOException)
			{
			}

			throw new SavedLoginException($"The saved login file {FilePath} cannot be written: {exception.Message}", exception);
		}
	}

	private sealed record StoredLogin(string Name, string ServiceUrl, string TenantId, string UserId, string? DisplayName, string ExpiresAt)
	{
		public SavedLoginView ToView() => new(Name, SavedLoginView.RemoteKind, ServiceUrl, TenantId, UserId, DisplayName, ExpiresAt);
	}

	private sealed record Secrets(string AccessToken, EntraRefreshState? EntraRefresh);

	/// <summary>The generated JSON metadata of the saved logins file and of the secrets in the credential store.</summary>
	[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, WriteIndented = true)]
	[JsonSerializable(typeof(Secrets))]
	[JsonSerializable(typeof(LoginFile))]
	private sealed partial class SavedLoginJson : JsonSerializerContext;

	private sealed class LoginFile
	{
		public int Version { get; set; }

		public string? ActiveName { get; set; }

		public List<StoredLogin> Logins { get; set; } = [];
	}
}
