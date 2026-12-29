using System.Text.Json;
using System.Text.Json.Serialization;
using AgentLogbook.Core.ShipyardData;

namespace AgentLogbook.Core.ProjectIdentity;

/// <summary>The explicit tracker project identity, login, tenant, and local folders of one alias in the map file.</summary>
public sealed record ProjectMapEntry(
	string Project,
	string Login,
	string Tenant,
	List<string> Paths);

/// <summary>The content of the map file: each project map alias has its explicit coordinates and folders. <c>Blocked</c> lists folders that are never a project.</summary>
public sealed record ProjectMapDocument(Dictionary<string, ProjectMapEntry> Projects, List<string>? Blocked = null);

/// <summary>A resolved project map entry matched by folder or by alias.</summary>
public readonly record struct ProjectMapMatch(
	string Alias,
	string Project,
	string Login,
	string Tenant,
	string? Path = null);

/// <summary>The map file of the user is not usable, or a change to it is not allowed.</summary>
public class ProjectMapException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>The folder of a command is on the block list, so it is never a project.</summary>
public sealed class ProjectBlockedException(string message) : ProjectMapException(message);

/// <summary>
/// The local map from project names to folders. A project can have many folders (clones, worktrees); a folder belongs to one project.
/// A folder is in a project when it is one of the folders of the map or is below one. When folders are nested, the longest one wins.
/// This is the only thing that decides the project of a folder.
/// </summary>
public sealed partial class ProjectMap(ShipyardLogbookFolder folder)
{
	public const string LocalLoginName = "local";
	public const string PersonalTenantName = "personal";
	private const string LegacyDefaultTenantName = "default";

	/// <summary>The generated JSON metadata of the file: web names, indented.</summary>
	[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, WriteIndented = true)]
	[JsonSerializable(typeof(ProjectMapDocument))]
	private sealed partial class MapJson : JsonSerializerContext;

	private static readonly StringComparison PathComparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
	private static readonly StringComparer PathComparer = OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

	/// <summary>
	/// The full physical path of a folder without a closing separator: a symbolic link in the path is followed, so the folder that a user
	/// writes and the working folder that the system reports (for example /var and /private/var on macOS) compare as equal.
	/// </summary>
	public static string Normalize(string path) => Normalize(path, 0);

	private static string Normalize(string path, int depth)
	{
		var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
		var root = Path.GetPathRoot(full) ?? string.Empty;
		var segments = full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
		var current = root;
		for (var index = 0; index < segments.Length; index++)
		{
			current = Path.Combine(current, segments[index]);
			var info = new DirectoryInfo(current);
			if (depth < 16 && info.Exists && info.LinkTarget is not null && info.ResolveLinkTarget(returnFinalTarget: true) is { } target)
			{
				// The target can run through other links (a link to /var/x where /var is a link): resolve the whole path again. The depth stops a loop of links.
				var rest = string.Join(Path.DirectorySeparatorChar, segments.Skip(index + 1));
				return Normalize(rest.Length == 0 ? target.FullName : Path.Combine(target.FullName, rest), depth + 1);
			}
		}

		return current;
	}

	/// <summary>Each project name with its folders, in the order of the file.</summary>
	public IReadOnlyDictionary<string, IReadOnlyList<string>> Load()
	{
		var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
		foreach (var (name, entry) in Read().Projects)
		{
			result[name] = entry.Paths;
		}

		return result;
	}

	/// <summary>Each project name with its folders and tenant binding, in the order of the file.</summary>
	public IReadOnlyDictionary<string, ProjectMapEntry> LoadEntries() => Read().Projects;

	/// <summary>The tenant binding of <paramref name="project"/>, or null when the project is not in the map or has no binding.</summary>
	public string? TenantOf(string project)
	{
		if (string.IsNullOrWhiteSpace(project))
		{
			return null;
		}

		return Read().Projects.TryGetValue(project.Trim(), out var entry) ? entry.Tenant : null;
	}

	/// <summary>Validates that <paramref name="tenant"/> is a non-empty tenant slug or alias and returns its trimmed name.</summary>
	/// <exception cref="ProjectMapException">The tenant name is empty or starts with a hyphen.</exception>
	public static string EnsureTenantRegistered(string tenant)
	{
		if (string.IsNullOrWhiteSpace(tenant))
		{
			throw new ProjectMapException("Tenant name must not be empty.");
		}

		var trimmed = tenant.Trim();
		if (trimmed.StartsWith('-'))
		{
			throw new ProjectMapException($"Tenant name '{trimmed}' is not valid.");
		}

		return trimmed;
	}

	/// <summary>Validates that <paramref name="login"/> is a non-empty login name and returns its trimmed value.</summary>
	/// <exception cref="ProjectMapException">The login name is empty or starts with a hyphen.</exception>
	public static string EnsureLoginValid(string login)
	{
		if (string.IsNullOrWhiteSpace(login))
		{
			throw new ProjectMapException("Login name must not be empty.");
		}

		var trimmed = login.Trim();
		if (trimmed.StartsWith('-'))
		{
			throw new ProjectMapException($"Login name '{trimmed}' is not valid.");
		}

		return trimmed;
	}

	private static string NormalizeTenant(string? tenant, bool tenantChecked = false)
	{
		if (tenant is null)
		{
			return PersonalTenantName;
		}

		var validated = tenantChecked ? tenant.Trim() : EnsureTenantRegistered(tenant);
		if (validated.Length == 0)
		{
			throw new ProjectMapException("Tenant name must not be empty.");
		}

		return string.Equals(validated, LegacyDefaultTenantName, StringComparison.OrdinalIgnoreCase)
			? PersonalTenantName
			: validated;
	}

	/// <summary>The blocked folders, in the order of the file.</summary>
	public IReadOnlyList<string> LoadBlocked() => Read().Blocked ?? [];

	/// <summary>True when <paramref name="directory"/> is exactly a blocked folder. A folder below a blocked folder is not blocked, so a blocked home folder does not block the projects in it.</summary>
	public bool IsBlocked(string directory)
	{
		var target = Normalize(directory);
		return (Read().Blocked ?? []).Any(blocked => string.Equals(blocked, target, PathComparison));
	}

	/// <summary>Blocks one folder: it is never a project, and no project can add it. A folder that is in a project is refused.</summary>
	public void Block(string path)
	{
		var normalized = Normalize(path);
		using var _ = Lock();
		var document = Read(holdingLock: true);
		if (OwnerOf(document, normalized) is { } owner)
		{
			throw new ProjectMapException($"The folder {normalized} belongs to the project \"{owner}\". Remove it from the project first.");
		}

		var blocked = document.Blocked ?? [];
		if (!blocked.Any(existing => string.Equals(existing, normalized, PathComparison)))
		{
			blocked.Add(normalized);
		}

		Write(document with { Blocked = blocked });
	}

	/// <summary>Removes a folder from the block list. Gives false when it was not blocked.</summary>
	public bool Unblock(string path)
	{
		var normalized = Normalize(path);
		using var _ = Lock();
		var document = Read(holdingLock: true);
		var blocked = document.Blocked ?? [];
		if (blocked.RemoveAll(existing => string.Equals(existing, normalized, PathComparison)) == 0)
		{
			return false;
		}

		Write(document with { Blocked = blocked });
		return true;
	}

	private static string? OwnerOf(ProjectMapDocument document, string normalized) =>
		document.Projects.FirstOrDefault(project => project.Value.Paths.Any(existing => string.Equals(existing, normalized, PathComparison))).Key;

	/// <summary>The entry for <paramref name="alias"/>, or null when no entry has that alias.</summary>
	public ProjectMapMatch? FindByAlias(string alias)
	{
		if (string.IsNullOrWhiteSpace(alias))
		{
			return null;
		}

		var trimmed = alias.Trim();
		foreach (var (key, entry) in Read().Projects)
		{
			if (string.Equals(key, trimmed, StringComparison.OrdinalIgnoreCase))
			{
				return new ProjectMapMatch(key, entry.Project, entry.Login, entry.Tenant, Path: null);
			}
		}

		return null;
	}

	/// <summary>The project of <paramref name="directory"/>, or null when no folder of the map holds it.</summary>
	public ProjectMapMatch? Find(string directory)
	{
		if (IsBlocked(directory))
		{
			return null;
		}

		var target = Normalize(directory);
		ProjectMapMatch? best = null;
		foreach (var (alias, entry) in Read().Projects)
		{
			foreach (var path in entry.Paths)
			{
				if (IsSameOrBelow(target, path) && (best is null || path.Length > best.Value.Path!.Length))
				{
					best = new ProjectMapMatch(alias, entry.Project, entry.Login, entry.Tenant, path);
				}
			}
		}

		return best;
	}

	/// <summary>The project that has exactly this folder in the map, or null.</summary>
	public string? OwnerOf(string path)
	{
		var normalized = Normalize(path);
		return Read().Projects.FirstOrDefault(project => project.Value.Paths.Any(existing => string.Equals(existing, normalized, PathComparison))).Key;
	}

	/// <summary>Adds a folder or folderless alias entry to the project map. A new alias makes a new entry. A folder that belongs to another entry is refused.</summary>
	/// <param name="tenantChecked">True when the caller has checked <paramref name="tenant"/> at the backend that it is for, such as a hosted service.
	/// Otherwise the local tenant registry must have it.</param>
	public void Add(
		string alias,
		string? path = null,
		string? tenant = null,
		bool tenantChecked = false,
		string? project = null,
		string? login = null)
	{
		alias = alias.Trim();
		if (alias.Length == 0)
		{
			throw new ProjectMapException("A project name cannot be empty.");
		}

		var validatedProject = project is null ? null : ValidateProjectIdentity(project);
		var validatedLogin = login is null ? null : EnsureLoginValid(login);
		var validatedTenant = tenant is null ? null : NormalizeTenant(tenant, tenantChecked);

		string? normalized = null;
		if (path is not null)
		{
			if (string.IsNullOrWhiteSpace(path))
			{
				throw new ProjectMapException("A project folder path cannot be empty.");
			}

			normalized = Normalize(path);
		}

		using var _ = Lock();
		var document = Read(holdingLock: true);
		if (normalized is not null)
		{
			if ((document.Blocked ?? []).Any(blocked => string.Equals(blocked, normalized, PathComparison)))
			{
				throw new ProjectMapException($"The folder {normalized} is blocked: it is never a project. Run: alog project unblock \"{normalized}\"");
			}

			foreach (var (name, entry) in document.Projects)
			{
				if (!string.Equals(name, alias, StringComparison.OrdinalIgnoreCase) && entry.Paths.Any(existing => string.Equals(existing, normalized, PathComparison)))
				{
					throw new ProjectMapException($"The folder {normalized} already belongs to the project \"{name}\".");
				}
			}
		}

		var key = document.Projects.Keys.FirstOrDefault(name => string.Equals(name, alias, StringComparison.OrdinalIgnoreCase)) ?? alias;
		if (!document.Projects.TryGetValue(key, out var current))
		{
			current = new ProjectMapEntry(
				validatedProject ?? key,
				validatedLogin ?? LocalLoginName,
				validatedTenant ?? PersonalTenantName,
				[]);
			document.Projects[key] = current;
		}
		else
		{
			current = current with
			{
				Project = validatedProject ?? current.Project,
				Login = validatedLogin ?? current.Login,
				Tenant = validatedTenant ?? current.Tenant,
			};
			document.Projects[key] = current;
		}

		if (normalized is not null && !current.Paths.Any(existing => string.Equals(existing, normalized, PathComparison)))
		{
			current.Paths.Add(normalized);
		}

		Write(document);
	}

	/// <summary>Changes the tenant binding of an existing project in the map. Every folder of the project shares this binding.</summary>
	/// <param name="tenantChecked">As in <see cref="Add"/>.</param>
	public void SetTenant(string project, string? tenant, bool tenantChecked = false) =>
		Bind(project, tenant: tenant ?? PersonalTenantName, tenantChecked: tenantChecked);

	/// <summary>Updates the target project identity, login, and/or tenant coordinates of an existing alias in the map.</summary>
	/// <param name="tenantChecked">As in <see cref="Add"/>.</param>
	public void Bind(
		string alias,
		string? project = null,
		string? login = null,
		string? tenant = null,
		bool tenantChecked = false)
	{
		alias = alias.Trim();
		if (alias.Length == 0)
		{
			throw new ProjectMapException("A project name cannot be empty.");
		}

		var validatedProject = project is null ? null : ValidateProjectIdentity(project);
		var validatedLogin = login is null ? null : EnsureLoginValid(login);
		var validatedTenant = tenant is null ? null : NormalizeTenant(tenant, tenantChecked);

		using var _ = Lock();
		var document = Read(holdingLock: true);
		var key = document.Projects.Keys.FirstOrDefault(name => string.Equals(name, alias, StringComparison.OrdinalIgnoreCase))
			?? throw new ProjectMapException($"The project \"{alias}\" is not in the project map.");

		var current = document.Projects[key];
		document.Projects[key] = current with
		{
			Project = validatedProject ?? current.Project,
			Login = validatedLogin ?? current.Login,
			Tenant = validatedTenant ?? current.Tenant,
		};
		Write(document);
	}

	private static string ValidateProjectIdentity(string project)
	{
		var trimmed = project.Trim();
		if (trimmed.Length == 0)
		{
			throw new ProjectMapException("A project identity cannot be empty.");
		}

		return trimmed;
	}

	/// <summary>
	/// Removes one folder of a project, or the whole project when <paramref name="path"/> is null. A project with no folders left is removed.
	/// Gives false when there was nothing to remove. The data of the project in the tracker is not touched.
	/// </summary>
	public bool Remove(string project, string? path)
	{
		using var _ = Lock();
		var document = Read(holdingLock: true);
		var key = document.Projects.Keys.FirstOrDefault(name => string.Equals(name, project.Trim(), StringComparison.OrdinalIgnoreCase));
		if (key is null)
		{
			return false;
		}

		if (path is null)
		{
			document.Projects.Remove(key);
		}
		else
		{
			var normalized = Normalize(path);
			if (document.Projects[key].Paths.RemoveAll(existing => string.Equals(existing, normalized, PathComparison)) == 0)
			{
				return false;
			}

			if (document.Projects[key].Paths.Count == 0)
			{
				document.Projects.Remove(key);
			}
		}

		Write(document);
		return true;
	}

	/// <summary>Holds a lock file while the map is read, changed and written, so two processes that add a folder at the same time both keep their change.</summary>
	private FileStream Lock()
	{
		folder.EnsureExists();
		var path = Path.Combine(folder.Path, $"{ShipyardLogbookFolder.ProjectMapFileName}.lock");
		var deadline = DateTime.UtcNow.AddSeconds(10);
		while (true)
		{
			try
			{
				return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
			}
			catch (IOException) when (DateTime.UtcNow < deadline)
			{
				Thread.Sleep(25);
			}
			catch (IOException exception)
			{
				throw new ProjectMapException($"The project map {folder.ProjectMapFile} is locked by another process: {exception.Message}", exception);
			}
		}
	}

	private static bool IsSameOrBelow(string target, string root)
	{
		if (!target.StartsWith(root, PathComparison))
		{
			return false;
		}

		return target.Length == root.Length || target[root.Length] == Path.DirectorySeparatorChar || root.EndsWith(Path.DirectorySeparatorChar);
	}

	private ProjectMapDocument Read(bool holdingLock = false)
	{
		if (!File.Exists(folder.ProjectMapFile))
		{
			return new ProjectMapDocument(new Dictionary<string, ProjectMapEntry>(StringComparer.OrdinalIgnoreCase));
		}

		var document = ReadCore(out var needsUpgrade);
		if (!needsUpgrade)
		{
			return document;
		}

		if (holdingLock)
		{
			Write(document);
			return document;
		}

		using var _ = Lock();
		document = ReadCore(out var stillNeedsUpgrade);
		if (stillNeedsUpgrade)
		{
			Write(document);
		}

		return document;
	}

	private ProjectMapDocument ReadCore(out bool needsUpgrade)
	{
		needsUpgrade = false;
		if (!File.Exists(folder.ProjectMapFile))
		{
			return new ProjectMapDocument(new Dictionary<string, ProjectMapEntry>(StringComparer.OrdinalIgnoreCase));
		}

		try
		{
			var document = JsonSerializer.Deserialize(File.ReadAllText(folder.ProjectMapFile), MapJson.Default.ProjectMapDocument);
			var projects = new Dictionary<string, ProjectMapEntry>(StringComparer.OrdinalIgnoreCase);
			var claimedPaths = new Dictionary<string, string>(PathComparer);
			foreach (var (name, entry) in document?.Projects ?? [])
			{
				if (entry?.Paths is null || entry.Paths.Any(string.IsNullOrWhiteSpace))
				{
					throw new JsonException($"The project \"{name}\" has no list of folders.");
				}

				string storedProject;
				if (string.IsNullOrWhiteSpace(entry.Project))
				{
					storedProject = name;
					needsUpgrade = true;
				}
				else
				{
					storedProject = entry.Project.Trim();
				}

				string storedLogin;
				if (string.IsNullOrWhiteSpace(entry.Login))
				{
					storedLogin = LocalLoginName;
					needsUpgrade = true;
				}
				else
				{
					storedLogin = EnsureLoginValid(entry.Login);
				}

				string storedTenant;
				if (string.IsNullOrWhiteSpace(entry.Tenant))
				{
					storedTenant = PersonalTenantName;
					needsUpgrade = true;
				}
				else
				{
					var validated = EnsureTenantRegistered(entry.Tenant);
					if (string.Equals(validated, LegacyDefaultTenantName, StringComparison.OrdinalIgnoreCase))
					{
						storedTenant = PersonalTenantName;
						needsUpgrade = true;
					}
					else
					{
						storedTenant = validated;
					}
				}

				// A folder that a person wrote by hand is compared in the same form as the folder of a command.
				var normalizedPaths = entry.Paths.Select(stored => Normalize(stored)).Distinct(PathComparer).ToList();
				foreach (var normalizedPath in normalizedPaths)
				{
					if (claimedPaths.TryGetValue(normalizedPath, out var existingAlias))
					{
						throw new ProjectMapException($"The folder {normalizedPath} already belongs to the project \"{existingAlias}\".");
					}

					claimedPaths[normalizedPath] = name;
				}

				projects.Add(name, new ProjectMapEntry(storedProject, storedLogin, storedTenant, normalizedPaths));
			}

			return new ProjectMapDocument(projects, (document?.Blocked ?? []).Where(stored => !string.IsNullOrWhiteSpace(stored)).Select(stored => Normalize(stored)).Distinct(PathComparer).ToList());
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
		{
			// A broken file is never replaced silently: the user keeps their map and fixes the file.
			throw new ProjectMapException($"The project map {folder.ProjectMapFile} cannot be read: {exception.Message}", exception);
		}
	}

	private void Write(ProjectMapDocument document)
	{
		folder.EnsureExists();
		var temporary = Path.Combine(folder.Path, $"{ShipyardLogbookFolder.ProjectMapFileName}.{Guid.NewGuid():N}.tmp");
		try
		{
			File.WriteAllText(temporary, JsonSerializer.Serialize(document, MapJson.Default.ProjectMapDocument));
			File.Move(temporary, folder.ProjectMapFile, overwrite: true);
		}
		finally
		{
			File.Delete(temporary);
		}
	}
}
