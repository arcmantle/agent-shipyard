using System.Text.RegularExpressions;
using AgentLogbook.Core.Synchronize;

namespace AgentLogbook.Core.Mirror;

/// <summary>The result of a mirror export: the project IDs that were written, in ordinal order, and the folder of each tenant.</summary>
public sealed record TenantMirrorResult(string TenantFolder, IReadOnlyList<string> ProjectIds, IReadOnlyList<string> Files, IReadOnlyList<RedactionFinding> Redactions)
{
	/// <summary>The projects that cannot be exported and were skipped, in ordinal order of the project ID. Their folders are not touched. Empty when every project was written.</summary>
	public IReadOnlyList<MirrorProjectFailure> SkippedProjects { get; init; } = [];
}

/// <summary>One project that cannot be mirrored. The message names the project and the broken record, and holds no secret.</summary>
public sealed record MirrorProjectFailure(string ProjectId, string Message);

/// <summary>The projects of one tenant after the check and the redaction, before the first write. Make it with <see cref="TenantMirror.Prepare"/>.</summary>
public sealed class PreparedTenantMirror
{
	internal PreparedTenantMirror(string tenantId, IReadOnlyList<string> projectIds, IReadOnlyList<(string Id, MirrorRedaction.Result Redacted)> selected, IReadOnlyList<MirrorProjectFailure> failures)
	{
		TenantId = tenantId;
		ProjectIds = projectIds;
		Selected = selected;
		Failures = failures;
	}

	internal string TenantId { get; }

	/// <summary>Every live project of the tenant, also those that cannot be exported.</summary>
	public IReadOnlyList<string> ProjectIds { get; }

	internal IReadOnlyList<(string Id, MirrorRedaction.Result Redacted)> Selected { get; }

	/// <summary>The projects that cannot be exported.</summary>
	public IReadOnlyList<MirrorProjectFailure> Failures { get; }

	/// <summary>The tenant has projects, and none of them can be exported.</summary>
	public bool AllProjectsFailed => Selected.Count == 0 && Failures.Count > 0;
}

/// <summary>
/// Writes the mirror of every project of a tenant: one full project archive for each project in <c>&lt;mirrorRoot&gt;/&lt;tenantId&gt;/projects/&lt;projectId&gt;/</c>.
/// The archives are version 3 archives without <c>generatedAt</c> and with personal instructions and history, so the same tracker data gives the same files and no commit.
/// The tenant-level section (<c>&lt;tenantId&gt;/tenant/</c>) is not written here.
/// </summary>
public static partial class TenantMirror
{
	public const string ProjectsFolder = "projects";

	[GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]*\z")]
	private static partial Regex SafeSegment();

	/// <summary>
	/// The first folder level of the mirror for one registered local tenant. Every registered tenant has its own database, but all of them act as the same
	/// login (<paramref name="identityTenantId"/>), so the login alone cannot name the folder. The <c>default</c> tenant keeps the login as its folder
	/// (the same folder as before there were more tenants). Another tenant gets <c>&lt;login&gt;.&lt;tenant name&gt;</c>. A tenant name has only lower-case letters, digits and hyphens,
	/// so it never holds a dot.
	/// </summary>
	public static string FolderFor(string identityTenantId, string registeredTenantName) =>
		registeredTenantName == "default" ? identityTenantId : $"{identityTenantId}.{registeredTenantName}";

	/// <summary>Writes the archive of each project into the mirror folder. Each project folder is replaced as a whole. A folder of a project that no longer exists stays as it is.</summary>
	/// <exception cref="ArchiveException">The tenant ID is not a safe folder name, a project cannot be exported, or a project folder breaks a rule of the archive. Nothing is written when a project cannot be exported.</exception>
	public static TenantMirrorResult Export(MigrationBundle bundle, string tenantId, string mirrorRoot)
	{
		var prepared = Prepare(bundle, tenantId);
		if (prepared.Failures.Count > 0)
		{
			throw new ArchiveException(prepared.Failures[0].Message);
		}

		return Export(prepared, mirrorRoot);
	}

	/// <summary>
	/// Checks and redacts every project of the tenant. A project that cannot be exported is not an exception: it is in <see cref="PreparedTenantMirror.Failures"/>,
	/// and the other projects stay ready. Nothing is written.
	/// </summary>
	/// <exception cref="ArchiveException">The tenant ID is not a safe folder name, or a project ID is not a lower-case UUID.</exception>
	public static PreparedTenantMirror Prepare(MigrationBundle bundle, string tenantId) => Prepare(bundle, tenantId, MirrorRedaction.Redact);

	/// <summary>The same, with the redaction as a seam: a test gives a redaction that fails for one project.</summary>
	internal static PreparedTenantMirror Prepare(MigrationBundle bundle, string tenantId, Func<MigrationBundle, MirrorRedaction.Result> redact, Action<string>? progress = null)
	{
		if (tenantId is null || !SafeSegment().IsMatch(tenantId) || tenantId.EndsWith('.') || tenantId.Contains(".."))
		{
			throw new ArchiveException("The tenant ID is not a safe folder name.");
		}

		MigrationBundles.Require(bundle);
		var projectHeads = bundle.Chains.Entities
			.Where(chain => chain.Head.Kind == "project" && !chain.Head.Tombstone)
			.Select(chain => chain.Head)
			.OrderBy(head => head.Id, StringComparer.Ordinal)
			.ToList();
		var projectIds = projectHeads.Select(head => head.Id).ToList();
		if (projectIds.Any(id => !Guid.TryParseExact(id, "D", out _) || id.Any(char.IsUpper)))
		{
			throw new ArchiveException("A project ID is not a lower-case UUID.");
		}

		// Select and check every project before the first write, so a damaged project does not leave a half-replaced mirror.
		// Secrets are redacted in the records, with the patches built again, so the archive that is written is valid and holds no secret in any revision.
		// A project that cannot be exported is named and skipped. The other projects go on.
		// The projects are independent, so a few run at the same time. Each project writes only its own slot, and the slots are read in the order of the project
		// IDs, so the result and the order of the failures are the same as for a sequential run. Nothing that the delegate throws is lost: every exception that the
		// loop catches is stored for its project, and any other exception is thrown again after the loop (the first one in the order of the project IDs).
		var slots = new (MirrorRedaction.Result? Redacted, MirrorProjectFailure? Failure, Exception? Error)[projectHeads.Count];
		var started = 0;
		Parallel.For(0, projectHeads.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 4) }, index =>
		{
			var id = projectHeads[index].Id;
			progress?.Invoke($"Reading project {Interlocked.Increment(ref started)} of {projectHeads.Count}: {projectHeads[index].Title}");
			try
			{
				slots[index].Redacted = redact(SelectProject(bundle, id));
			}
			catch (ArchiveException exception)
			{
				slots[index].Failure = new MirrorProjectFailure(id, exception.Message);
			}
			catch (SynchronizeException exception)
			{
				// The redaction builds the patches again and can refuse a record that the selection let through.
				slots[index].Failure = new MirrorProjectFailure(id, $"Project {id} cannot be mirrored: {exception.Message}");
			}
			catch (Exception exception)
			{
				slots[index].Error = exception;
			}
		});

		var selected = new List<(string Id, MirrorRedaction.Result Redacted)>();
		var failures = new List<MirrorProjectFailure>();
		for (var index = 0; index < slots.Length; index++)
		{
			if (slots[index].Error is { } error)
			{
				System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
			}

			if (slots[index].Failure is { } failure)
			{
				failures.Add(failure);
			}
			else
			{
				selected.Add((projectHeads[index].Id, slots[index].Redacted!));
			}
		}

		return new PreparedTenantMirror(tenantId, projectIds, selected, failures);
	}

	/// <summary>
	/// Writes the projects of <paramref name="prepared"/> that can be exported. The folder of a skipped project is not touched, and the skipped projects are in
	/// <see cref="TenantMirrorResult.SkippedProjects"/>.
	/// </summary>
	/// <exception cref="ArchiveException">A mirror folder breaks a rule of the archive. Nothing is written for the tenant that has the problem.</exception>
	public static TenantMirrorResult Export(PreparedTenantMirror prepared, string mirrorRoot, Action<string>? progress = null)
	{
		var tenantId = prepared.TenantId;
		var selected = prepared.Selected;
		var root = Path.GetFullPath(mirrorRoot);
		var projectsFolder = Path.Combine(root, tenantId, ProjectsFolder);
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
		var written = 0;
		foreach (var (projectId, redacted) in selected)
		{
			written++;
			progress?.Invoke($"Writing project {written} of {selected.Count}");
			var result = ProjectArchive.Write(redacted.Bundle, projectId, Path.Combine(projectsFolder, projectId), root, includeInstructions: true, force: true, mirror: true);
			files.AddRange(result.Files);
		}

		files.Sort(StringComparer.Ordinal);
		return new TenantMirrorResult(Path.Combine(root, tenantId), [.. selected.Select(item => item.Id)], files, [.. selected.SelectMany(item => item.Redacted.Findings)])
		{
			SkippedProjects = prepared.Failures,
		};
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
