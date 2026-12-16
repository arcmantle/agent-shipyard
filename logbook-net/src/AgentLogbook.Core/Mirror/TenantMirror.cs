using System.Text.RegularExpressions;
using AgentLogbook.Core.Synchronize;

namespace AgentLogbook.Core.Mirror;

/// <summary>The result of a mirror export: the project IDs that were written, in ordinal order, and the folder of each tenant.</summary>
public sealed record TenantMirrorResult(string TenantFolder, IReadOnlyList<string> ProjectIds, IReadOnlyList<string> Files, IReadOnlyList<RedactionFinding> Redactions);

/// <summary>
/// Writes the mirror of every project of a tenant: one full project archive for each project in <c>&lt;mirrorRoot&gt;/&lt;tenantId&gt;/projects/&lt;projectId&gt;/</c>.
/// The archives are version 2 archives without <c>generatedAt</c> and with personal instructions and history, so the same tracker data gives the same files and no commit.
/// The tenant-level section (<c>&lt;tenantId&gt;/tenant/</c>) is not written here.
/// </summary>
public static partial class TenantMirror
{
	public const string ProjectsFolder = "projects";

	[GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]*\z")]
	private static partial Regex SafeSegment();

	/// <summary>Writes the archive of each project into the mirror folder. Each project folder is replaced as a whole. A folder of a project that no longer exists stays as it is.</summary>
	/// <exception cref="ArchiveException">The tenant ID is not a safe folder name, or a project folder breaks a rule of the archive.</exception>
	/// 
	public static TenantMirrorResult Export(MigrationBundle bundle, string tenantId, string mirrorRoot)
	{
		if (tenantId is null || !SafeSegment().IsMatch(tenantId) || tenantId.EndsWith('.') || tenantId.Contains(".."))
		{
			throw new ArchiveException("The tenant ID is not a safe folder name.");
		}

		MigrationBundles.Require(bundle);
		var root = Path.GetFullPath(mirrorRoot);
		var projectsFolder = Path.Combine(root, tenantId, ProjectsFolder);
		var projectIds = bundle.Chains.Entities
			.Where(chain => chain.Head.Kind == "project" && !chain.Head.Tombstone)
			.Select(chain => chain.Head.Id)
			.Order(StringComparer.Ordinal)
			.ToList();
		if (projectIds.Any(id => !Guid.TryParseExact(id, "D", out _) || id.Any(char.IsUpper)))
		{
			throw new ArchiveException("A project ID is not a lower-case UUID.");
		}

		// Select and check every project before the first write, so a damaged project does not leave a half-replaced mirror.
		// Secrets are redacted in the records, with the hash chain built again, so the archive that is written is valid and holds no secret in any revision.
		var selected = projectIds.Select(id => (Id: id, Redacted: MirrorRedaction.Redact(SelectProject(bundle, id)))).ToList();
		try
		{
			Directory.CreateDirectory(root);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw new ArchiveException("The mirror folder cannot be created.");
		}

		// A link would send the write outside the mirror root.
		foreach (var folder in new[] { Path.Combine(root, tenantId), projectsFolder })
		{
			if (new DirectoryInfo(folder).LinkTarget is not null || File.Exists(folder))
			{
				throw new ArchiveException("A mirror folder must not be a link or a file.");
			}
		}

		if (Directory.Exists(projectsFolder))
		{
			// A killed run can leave the staging or backup folder of the archive writer. It must not reach git.
			foreach (var stale in Directory.GetFileSystemEntries(projectsFolder, ".logbook-*"))
			{
				if (Directory.Exists(stale))
				{
					Directory.Delete(stale, recursive: true);
				}
				else
				{
					File.Delete(stale);
				}
			}
		}

		var files = new List<string>();
		foreach (var (projectId, redacted) in selected)
		{
			var result = ProjectArchive.Write(redacted.Bundle, projectId, Path.Combine(projectsFolder, projectId), root, includeInstructions: true, force: true, mirror: true);
			files.AddRange(result.Files);
		}

		files.Sort(StringComparer.Ordinal);
		return new TenantMirrorResult(Path.Combine(root, tenantId), projectIds, files, [.. selected.SelectMany(item => item.Redacted.Findings)]);
	}

	private static MigrationBundle SelectProject(MigrationBundle bundle, string projectId)
	{
		try
		{
			return ProjectBundle.Select(bundle, projectId, includeInstructions: true);
		}
		catch (SynchronizeException exception)
		{
			throw new ArchiveException($"Project {projectId} cannot be mirrored: {exception.Message}");
		}
	}
}
