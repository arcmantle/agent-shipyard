using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgentLogbook.Core.Processes;
using AgentLogbook.Core.Synchronize;

namespace AgentLogbook.Core.Mirror;

/// <summary>One tenant of a mirror run: where its data comes from and the first folder level that it writes to.</summary>
/// <param name="Label">The name of the tenant in messages (the registered tenant name). It is a safe short name, never a secret.</param>
/// <param name="Folder">The first folder level of the mirror for this tenant. Use <see cref="TenantMirror.FolderFor"/>. Two tenants must not share it.</param>
/// <param name="Bundle">Gives the migration bundle of the tenant. The run calls it once, before the first git step.</param>
/// <param name="TenantContent">
/// The seam for the tenant folder (<c>&lt;folder&gt;/tenant/</c>). It gives the tenant-level data, or <see langword="null"/> when no source exists.
/// When it is <see langword="null"/>, or it gives <see langword="null"/>, the run does not create, change or delete the tenant folder.
/// The seam gives the live data: the run redacts it (<see cref="MirrorRedaction.RedactTenant"/>) before it writes a file.
/// </param>
public sealed record MirrorTenant(
	string Label,
	string Folder,
	Func<CancellationToken, Task<MigrationBundle>> Bundle,
	Func<CancellationToken, Task<TenantArchiveContent?>>? TenantContent = null);

/// <summary>What one mirror run needs.</summary>
/// <param name="RepoUrl">The Git repository URL. It can hold credentials, so it is never shown: use <c>UserSettings.MaskRepo</c> for a display.</param>
/// <param name="CloneFolder">The persistent clone. The feature owns it: the run resets it to the remote branch.</param>
/// <param name="Tenants">
/// The tenants to mirror, in one commit and one push. A failure in one tenant does not stop the others: the folder of a failed tenant stays as the last
/// commit has it, and the failure is in the result. A tenant that is not in the list keeps its folder.
/// </param>
public sealed record GitMirrorRequest(string RepoUrl, string CloneFolder, IReadOnlyList<MirrorTenant> Tenants)
{
	/// <summary>
	/// Optional. Called with a short text for each step of the run (reading a project, writing, committing, pushing, a retry wait). The text holds no secret:
	/// it is cleaned like a message of the result. The call must be fast and must not throw. When it is <see langword="null"/>, the run is silent.
	/// </summary>
	public Action<string>? Progress { get; init; }

	/// <summary>One tenant, with <paramref name="tenantId"/> as its folder.</summary>
	public GitMirrorRequest(
		string repoUrl,
		string cloneFolder,
		string tenantId,
		Func<CancellationToken, Task<MigrationBundle>> bundle,
		Func<CancellationToken, Task<TenantArchiveContent?>>? tenantContent = null)
		: this(repoUrl, cloneFolder, [new MirrorTenant("default", tenantId, bundle, tenantContent)])
	{
	}
}

public enum GitMirrorOutcome
{
	/// <summary>The mirror had no change. There is no new commit.</summary>
	NoChange,

	/// <summary>One commit was made and pushed.</summary>
	Pushed,

	/// <summary>The run failed. <see cref="GitMirrorResult.Message"/> has the cause.</summary>
	Failed,

	/// <summary>
	/// At least one tenant or one project failed and something was mirrored. What was mirrored is committed and pushed (or had no change).
	/// This is not a success: <see cref="GitMirrorResult.TenantFailures"/>, <see cref="GitMirrorResult.ProjectFailures"/> and the message name the failures.
	/// </summary>
	PartialFailure,

	/// <summary>Another run uses the clone. Nothing was done.</summary>
	Busy,
}

/// <summary>The result of one run. The message has no secret and no URL credentials.</summary>
/// <param name="Attempts">The number of tries, also those that failed.</param>
/// <param name="Redactions">The redactions in the mirror files: file names and detector names, never a secret.</param>
/// <param name="TenantFailures">The tenants that failed in a run that went on with the other tenants. The messages have no secret.</param>
public sealed record GitMirrorResult(
	GitMirrorOutcome Outcome,
	string Message,
	int Attempts,
	IReadOnlyList<RedactionFinding> Redactions,
	IReadOnlyList<MirrorTenantFailure>? TenantFailures = null)
{
	public bool Succeeded => Outcome is GitMirrorOutcome.NoChange or GitMirrorOutcome.Pushed;

	public IReadOnlyList<MirrorTenantFailure> TenantFailures { get; init; } = TenantFailures ?? [];

	/// <summary>The projects that cannot be exported and were skipped. The other projects of the tenant are mirrored. The messages name the broken record and have no secret.</summary>
	public IReadOnlyList<MirrorTenantProjectFailure> ProjectFailures { get; init; } = [];
}

/// <summary>One project that cannot be exported, with the tenant that holds it. The message names the project and the broken record, and has no secret.</summary>
public sealed record MirrorTenantProjectFailure(string TenantLabel, string ProjectId, string Message);

/// <summary>One tenant that failed in a mirror run. The message has no secret and no connection string.</summary>
public sealed record MirrorTenantFailure(string Label, string Message);

/// <summary>
/// Mirrors all projects of every given tenant to a Git repository: one persistent clone, the folders from <see cref="TenantMirror"/> replaced as a whole
/// (each tenant in its own first-level folder), secrets redacted, one commit for all tenants when something changed, and a fast-forward push.
/// The run never forces a push. A tenant that fails does not stop the others.
/// A failure of the network is tried again; a rejected push, an authentication failure and every other failure stop the run.
/// </summary>
public sealed partial class GitMirror
{
	/// <summary>The waits before retry 1, 2 and 3: three retries after the first try.</summary>
	public static IReadOnlyList<TimeSpan> DefaultRetryWaits { get; } = [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2)];

	public const string CommitAuthorName = "Agent Logbook";
	public const string CommitAuthorEmail = "agent-logbook@localhost";
	public const string DefaultBranch = "main";

	/// <summary>The folder name of the persistent clone, in the logbook folder of the Shipyard data folder.</summary>
	public const string CloneFolderName = "backup-repo";

	private static readonly TimeSpan NetworkTimeout = TimeSpan.FromMinutes(5);
	private static readonly TimeSpan LocalTimeout = TimeSpan.FromMinutes(1);
	private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
	private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

	private readonly IProcessRunner _runner;
	private readonly TimeProvider _clock;
	private readonly Func<TimeSpan, CancellationToken, Task> _delay;
	private readonly IReadOnlyList<TimeSpan> _waits;

	/// <summary>The redaction of one project. A test gives one that fails for a project; the default is the real redaction.</summary>
	internal Func<MigrationBundle, MirrorRedaction.Result> RedactProject { get; init; } = MirrorRedaction.Redact;

	/// <param name="delay">Waits between tries. Tests give a function that does not sleep.</param>
	/// <param name="retryWaits">One wait for each retry. Its count is the number of retries.</param>
	public GitMirror(IProcessRunner runner, TimeProvider? clock = null, Func<TimeSpan, CancellationToken, Task>? delay = null, IReadOnlyList<TimeSpan>? retryWaits = null)
	{
		_runner = runner;
		_clock = clock ?? TimeProvider.System;
		_delay = delay ?? ((time, token) => Task.Delay(time, token));
		_waits = retryWaits ?? DefaultRetryWaits;
	}

	/// <summary>Runs the mirror. A failure is a result with <see cref="GitMirrorOutcome.Failed"/>, not an exception.</summary>
	/// <exception cref="OperationCanceledException">The caller cancelled the run.</exception>
	public async Task<GitMirrorResult> RunAsync(GitMirrorRequest request, CancellationToken cancellationToken)
	{
		try
		{
			return await RunCoreAsync(request, cancellationToken);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			return Failed($"The mirror folder or the clone cannot be used: {Clean(exception.Message, request.RepoUrl)}", 0, []);
		}
	}

	private async Task<GitMirrorResult> RunCoreAsync(GitMirrorRequest request, CancellationToken cancellationToken)
	{
		var clone = Path.GetFullPath(request.CloneFolder);
		using var gate = TryLock(clone);
		if (gate is null)
		{
			return new GitMirrorResult(GitMirrorOutcome.Busy, "Another mirror run uses the clone. Nothing was done.", 0, []);
		}

		var loaded = new List<LoadedTenant>();
		var failures = new List<TenantFailure>();
		var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		if (request.Tenants.Count == 0)
		{
			return Failed("There is no tenant to mirror.", 0, []);
		}

		foreach (var tenant in request.Tenants)
		{
			if (!folders.Add(tenant.Folder))
			{
				failures.Add(new TenantFailure(tenant.Label, "The mirror folder of this tenant has the same name as the folder of another tenant. Nothing was written for it.", []));
				continue;
			}

			try
			{
				Report(request, request.Tenants.Count == 1 ? "Reading the data" : $"Reading the data of tenant {tenant.Label}");
					var bundle = await tenant.Bundle(cancellationToken);
				var content = tenant.TenantContent is null ? null : await tenant.TenantContent(cancellationToken);
				// Every project is checked before git starts. A project that cannot be exported is named and skipped.
				var prepared = TenantMirror.Prepare(bundle, tenant.Folder, RedactProject, request.Progress is null ? null : text => Report(request, text));
				if (prepared.AllProjectsFailed)
				{
					var named = prepared.Failures.Select(failure => new MirrorTenantProjectFailure(tenant.Label, failure.ProjectId, Clean(failure.Message, request.RepoUrl, ProjectMessageLimit))).ToList();
					failures.Add(new TenantFailure(
						tenant.Label,
						$"None of the {named.Count} projects of this tenant can be exported. Nothing was written for it. {string.Join(" ", named.Select(failure => failure.Message))}",
						[],
						named));
					continue;
				}

				loaded.Add(new LoadedTenant(tenant, bundle, content, prepared));
			}
			catch (ArchiveException exception)
			{
				failures.Add(new TenantFailure(tenant.Label, $"The mirror files could not be written: {Clean(exception.Message, request.RepoUrl)}", []));
			}
			catch (Exception exception) when (exception is not OperationCanceledException)
			{
				failures.Add(new TenantFailure(tenant.Label, $"The data to mirror could not be read: {Clean(exception.Message, request.RepoUrl)}", []));
			}
		}

		if (loaded.Count == 0)
		{
			return Failed(AllFailedMessage(failures, request.Tenants.Count), 0, [], failures);
		}

		for (var attempt = 1; ; attempt++)
		{
			try
			{
									var done = await AttemptAsync(request, clone, loaded, failures, attempt, cancellationToken);
				return done with { Attempts = attempt };
			}
			catch (GitStepException exception) when (exception.Transient && attempt <= _waits.Count)
			{
									Report(request, $"Network error, retry in {(int)Math.Ceiling(_waits[attempt - 1].TotalSeconds)} s (attempt {attempt + 1} of {_waits.Count + 1})");
					await _delay(_waits[attempt - 1], cancellationToken);
			}
			catch (GitStepException exception)
			{
				var suffix = exception.Transient ? $" The run stopped after {attempt} tries. The next scheduled day tries again." : string.Empty;
				var others = failures.Count == 0 ? string.Empty : $" Other failures: {FailureList(failures)}";
				return Failed(exception.Message + suffix + others, attempt, exception.Redactions, failures);
			}
		}
	}

	private sealed record LoadedTenant(MirrorTenant Tenant, MigrationBundle Bundle, TenantArchiveContent? Content, PreparedTenantMirror Prepared);

	private sealed record TenantFailure(string Label, string Message, IReadOnlyList<RedactionFinding> Redactions, IReadOnlyList<MirrorTenantProjectFailure>? ProjectFailures = null);

	/// <summary>A message about one project is longer than other messages: it names the record and, for a relation, both ends.</summary>
	private const int ProjectMessageLimit = 700;

	private sealed record TenantDone(MirrorTenant Tenant, TenantMirrorResult Exported, IReadOnlyList<RedactionFinding> Findings);

	private static GitMirrorResult Failed(string message, int attempts, IReadOnlyList<RedactionFinding> redactions, IReadOnlyList<TenantFailure>? failures = null) =>
		new(GitMirrorOutcome.Failed, message, attempts, redactions, [.. (failures ?? []).Select(failure => new MirrorTenantFailure(failure.Label, failure.Message))])
		{
			ProjectFailures = [.. (failures ?? []).SelectMany(failure => failure.ProjectFailures ?? [])],
		};

	/// <summary>One tenant: that message as it is. More tenants: every tenant with its message.</summary>
	private static string AllFailedMessage(IReadOnlyList<TenantFailure> failures, int tenantCount) =>
		tenantCount == 1 ? failures[0].Message : $"The mirror failed for all {tenantCount} tenants. {FailureList(failures)}";

	private static string FailureList(IEnumerable<TenantFailure> failures) => string.Join(" ", failures.Select(failure => $"Tenant {failure.Label}: {failure.Message}"));

	private async Task<GitMirrorResult> AttemptAsync(GitMirrorRequest request, string clone, IReadOnlyList<LoadedTenant> loaded, IReadOnlyList<TenantFailure> readFailures, int attempt, CancellationToken cancellationToken)
	{
		var git = new GitCommands(_runner, request.RepoUrl, clone);
		Report(request, "Cloning or fetching the repository");
		var branch = await git.PrepareCloneAsync(cancellationToken);

		var done = new List<TenantDone>();
		var projectFailures = new List<MirrorTenantProjectFailure>();
		var failures = new List<TenantFailure>(readFailures);
				foreach (var item in loaded)
		{
			Report(request, loaded.Count == 1 ? "Writing files" : $"Writing files of tenant {item.Tenant.Label}");
			// One tenant at a time. A failure undoes the folder of this tenant only, and the other tenants go on.
			try
			{
				var exported = TenantMirror.Export(item.Prepared, clone, request.Progress is null ? null : text => Report(request, text));
				// The seam gives the live data. The tenant section is redacted in the record model, as the projects are, before any file is written.
									Report(request, "Redacting secrets");
					var tenantRedaction = item.Content is null ? null : MirrorRedaction.RedactTenant(item.Content);
				WriteTenantFolder(clone, item.Tenant.Folder, tenantRedaction?.Tenant);
				// The records were redacted before they were written. The scan of the files is the second guard: it must find nothing in the project folders.
				List<RedactionFinding> findings = [.. exported.Redactions, .. tenantRedaction?.Findings ?? [], .. RedactAndCheck(Path.Combine(clone, item.Tenant.Folder), clone)];
				done.Add(new TenantDone(item.Tenant, exported, findings));
				projectFailures.AddRange(exported.SkippedProjects.Select(skipped => new MirrorTenantProjectFailure(item.Tenant.Label, skipped.ProjectId, Clean(skipped.Message, request.RepoUrl, ProjectMessageLimit))));
			}
			catch (Exception exception) when (exception is ArchiveException or SynchronizeException or IOException or UnauthorizedAccessException)
			{
				failures.Add(new TenantFailure(item.Tenant.Label, $"The mirror files could not be written: {Clean(exception.Message, request.RepoUrl)}", []));
				await git.RestoreFolderAsync(item.Tenant.Folder, cancellationToken);
			}
			catch (GitStepException exception) when (!exception.Transient)
			{
				failures.Add(new TenantFailure(item.Tenant.Label, exception.Message, exception.Redactions));
				await git.RestoreFolderAsync(item.Tenant.Folder, cancellationToken);
			}
		}

		if (done.Count == 0)
		{
			return Failed(AllFailedMessage(failures, request.Tenants.Count), 1, [.. failures.SelectMany(failure => failure.Redactions)], failures);
		}

		try
		{
			File.WriteAllText(Path.Combine(clone, ".gitattributes"), "* -text\n", Utf8);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw new GitStepException($"The mirror files could not be written: {Clean(exception.Message, request.RepoUrl)}", transient: false);
		}

		List<RedactionFinding> redactions = [.. done.SelectMany(item => item.Findings)];
				Report(request, "Committing");
		await git.RunAsync(["add", "-A"], LocalTimeout, cancellationToken);
		var changes = (await git.RunAsync(["status", "--porcelain"], LocalTimeout, cancellationToken)).Output.Trim();
		var committed = changes.Length > 0;
		if (committed)
		{
			var stamp = _clock.GetUtcNow().ToString("yyyy-MM-dd HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
			await git.RunAsync(
				["-c", $"user.name={CommitAuthorName}", "-c", $"user.email={CommitAuthorEmail}", "-c", "commit.gpgsign=false", "commit", "--quiet", "--no-verify", "-m", $"Agent Logbook mirror {stamp}"],
				LocalTimeout,
				cancellationToken);
		}

		var projects = done.Sum(item => item.Exported.ProjectIds.Count);
		var inTenants = request.Tenants.Count == 1 ? string.Empty : $" in {done.Count} tenants";
		// A first push that failed leaves a commit that the remote does not have. Push it, also when this run has no change.
		var pushed = committed || await git.HasUnpushedCommitsAsync(branch, cancellationToken);
		if (pushed)
		{
						Report(request, $"Pushing (attempt {attempt})");
			await git.PushAsync(branch, redactions, cancellationToken);
		}

		var core = pushed
			? $"Pushed the mirror of {projects} projects{inTenants} to branch {branch}."
			: $"No change in {projects} projects{inTenants}. There is nothing to commit.";
		if (failures.Count == 0 && projectFailures.Count == 0)
		{
			return new GitMirrorResult(pushed ? GitMirrorOutcome.Pushed : GitMirrorOutcome.NoChange, core + Summary(redactions), 1, redactions);
		}

		var reasons = new List<string>();
		if (failures.Count > 0)
		{
			reasons.Add($"{failures.Count} of {request.Tenants.Count} tenants failed and the other {done.Count} are done.");
		}

		if (projectFailures.Count > 0)
		{
			var projectCount = done.Sum(item => item.Exported.ProjectIds.Count + item.Exported.SkippedProjects.Count);
			reasons.Add($"{projectFailures.Count} of {projectCount} projects could not be exported and were skipped. Their folders keep the files of the last commit.");
		}

		var tenantList = failures.Count == 0 ? string.Empty : $" {FailureList(failures)}";
		var projectList = projectFailures.Count == 0
			? string.Empty
			: " " + string.Join(" ", projectFailures.Select(failure => request.Tenants.Count == 1 ? failure.Message : $"Tenant {failure.TenantLabel}: {failure.Message}"));
		var message = $"Partial failure: {string.Join(" ", reasons)} {core}{tenantList}{projectList}{Summary(redactions)}";
		return new GitMirrorResult(GitMirrorOutcome.PartialFailure, message, 1, redactions, [.. failures.Select(failure => new MirrorTenantFailure(failure.Label, failure.Message))])
		{
			ProjectFailures = projectFailures,
		};
	}

		/// <summary>Tells the caller of the run about one step. The text is cleaned, because a project title is data of the user. A failing callback never stops the run.</summary>
	private static void Report(GitMirrorRequest request, string text)
	{
		if (request.Progress is null)
		{
			return;
		}

		try
		{
			request.Progress(Clean(text, request.RepoUrl, 120));
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			// Progress is only a display. It must not change the result of the mirror.
		}
	}

	private static string Summary(List<RedactionFinding> redactions) =>
		redactions.Count == 0 ? string.Empty : $" Redacted {redactions.Sum(finding => finding.Count)} secret-like values in {redactions.Select(finding => finding.FileName).Distinct().Count()} files.";

	// The tenant folder only changes when the seam gives content: without a source the folder stays as it is.
	private static void WriteTenantFolder(string clone, string tenantId, TenantArchiveContent? tenant)
	{
		if (tenant is null)
		{
			return;
		}

		var folder = Path.Combine(clone, tenantId, TenantArchive.Folder);
		if (Directory.Exists(folder))
		{
			Directory.Delete(folder, recursive: true);
		}

		var root = Path.Combine(clone, tenantId);
		foreach (var (path, content) in TenantArchive.Files(tenant, mirror: true))
		{
			var target = Path.GetFullPath(Path.Combine(root, path));
			if (!target.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
			{
				throw new ArchiveException($"Invalid archive path: {path}.");
			}

			Directory.CreateDirectory(Path.GetDirectoryName(target)!);
			File.WriteAllBytes(target, content);
		}
	}

	/// <summary>
	/// Redacts every text file of the tenant folder, then checks that each JSON file still parses. A broken JSON file stops the run before the commit.
	/// The failure names the file only: it never holds file text.
	/// </summary>
	private static List<RedactionFinding> RedactAndCheck(string tenantFolder, string clone)
	{
		var findings = new List<RedactionFinding>();
		if (!Directory.Exists(tenantFolder))
		{
			return findings;
		}

		// The files are independent, so a few are read, redacted and written at the same time. Each file writes only its own slot, and the slots are read in the
		// ordinal order of the file paths, so the findings, the broken list and the first exception are the same as for a sequential run.
		var paths = Directory.EnumerateFiles(tenantFolder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray();
		var slots = new (IReadOnlyList<RedactionFinding>? Findings, string? Broken, Exception? Error)[paths.Length];
		Parallel.For(0, paths.Length, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 4) }, index =>
		{
			var file = paths[index];
			try
			{
				var name = Path.GetRelativePath(clone, file).Replace('\\', '/');
				string text;
				try
				{
					text = StrictUtf8.GetString(File.ReadAllBytes(file));
				}
				catch (DecoderFallbackException)
				{
					return; // An image or other binary file: nothing to redact.
				}

				var result = SecretRedactor.Redact(name, text);
				if (!result.Changed)
				{
					return;
				}

				File.WriteAllBytes(file, Utf8.GetBytes(result.Text));
				slots[index].Findings = result.Findings;
				if (file.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && !IsJson(result.Text))
				{
					slots[index].Broken = name;
				}
			}
			catch (Exception exception)
			{
				slots[index].Error = exception;
			}
		});

		var broken = new List<string>();
		foreach (var slot in slots)
		{
			if (slot.Error is { } error)
			{
				System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
			}

			if (slot.Findings is not null)
			{
				findings.AddRange(slot.Findings);
			}

			if (slot.Broken is not null)
			{
				broken.Add(slot.Broken);
			}
		}

		if (broken.Count > 0)
		{
			throw new GitStepException(
				$"Redaction broke the JSON in {string.Join(", ", broken)}. Nothing was committed or pushed. Remove the secret-like text from the record to fix this.",
				transient: false,
				findings);
		}

		return findings;
	}

	private static bool IsJson(string text)
	{
		try
		{
			using var document = JsonDocument.Parse(text);
			return true;
		}
		catch (JsonException)
		{
			return false;
		}
	}

	private static FileStream? TryLock(string clone)
	{
		var path = clone.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + ".lock";
		try
		{
			Directory.CreateDirectory(Path.GetDirectoryName(path)!);
			return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
		}
		catch (IOException)
		{
			return null;
		}
	}

	/// <summary>Text for a message: URL credentials and secret-like strings removed, the repository URL removed, one line, short.</summary>
	internal static string Clean(string text, string repoUrl, int maxLength = 300)
	{
		if (repoUrl.Length > 0)
		{
			text = text.Replace(repoUrl, "<repository>", StringComparison.Ordinal);
		}

		text = DatabaseUrl().Replace(text, "<database-url>");
		text = Credentials().Replace(text, "${scheme}***@");
		text = ConnectionStringPart().Replace(text, "${key}=<hidden>");
		text = QuotedIdentity().Replace(text, "${key} <hidden>");
		text = SecretRedactor.Redact("git-output", text).Text;
		text = Whitespace().Replace(text, " ").Trim();
		return text.Length > maxLength ? text[..maxLength] + "..." : text;
	}

	[GeneratedRegex(@"(?<scheme>[A-Za-z][A-Za-z0-9+.-]*://)[^/\s]*@")]
	private static partial Regex Credentials();

	/// <summary>
	/// A key of a database connection string with its value, as <c>key=value</c> or <c>key: value</c>. A value in double or single quotes ends at the closing quote
	/// (a doubled quote is a quote in the value, and a semicolon inside is part of the value). A quote that is never closed hides the rest of the line.
	/// An unquoted value ends at the next semicolon or line end. A failure of a tenant database can quote one.
	/// </summary>
	[GeneratedRegex(@"\b(?<key>password|pwd|user\s?id|uid|username|host|server|data source|port|database|initial catalog)\s*[=:]\s*(?:""(?:[^""]|"""")*""|'(?:[^']|'')*'|[""'][^\r\n]*|[^;\r\n]*)", RegexOptions.IgnoreCase)]
	private static partial Regex ConnectionStringPart();

	/// <summary>A database URL: the whole text up to the next space goes, not only the user info.</summary>
	[GeneratedRegex(@"\bpostgres(?:ql)?://\S*", RegexOptions.IgnoreCase)]
	private static partial Regex DatabaseUrl();

	/// <summary>The quoted name of a user, role, host or database in a server message, for example <c>password authentication failed for user "alice"</c>.</summary>
	[GeneratedRegex(@"\b(?<key>for user|user|role|host|database)\s+(?:""[^""]*""|'[^']*')", RegexOptions.IgnoreCase)]
	private static partial Regex QuotedIdentity();

	[GeneratedRegex(@"\s+")]
	private static partial Regex Whitespace();

	/// <summary>One failed step. It is transient when a new try can help (network, timeout).</summary>
	internal sealed class GitStepException(string message, bool transient, IReadOnlyList<RedactionFinding>? redactions = null) : Exception(message)
	{
		public bool Transient { get; } = transient;

		public IReadOnlyList<RedactionFinding> Redactions { get; } = redactions ?? [];
	}

	/// <summary>The git steps of one try. Every call has no prompt and a timeout, and a failure is turned into a <see cref="GitStepException"/>.</summary>
	private sealed class GitCommands(IProcessRunner runner, string repoUrl, string clone)
	{
		private static readonly IReadOnlyDictionary<string, string?> Environment = new Dictionary<string, string?>
		{
			["GIT_TERMINAL_PROMPT"] = "0",
			["GCM_INTERACTIVE"] = "never",
			["LC_ALL"] = "C",
		};

		private static readonly string[] Prefix = ["-c", "credential.interactive=never", "-c", "core.autocrlf=false", "-c", "core.quotepath=off"];

		/// <summary>The helper that reads the token of <c>gh auth login</c>. Git starts it and reads the token from it. The tool never holds the token.</summary>
		internal const string GitHubHelper = "credential.helper=!gh auth git-credential";

		private string[] _prefix = Prefix;

		private static readonly string[] NotTransient =
		[
			"permission denied", "authentication failed", "could not read username", "could not read password", "terminal prompts disabled",
			"repository not found", "not found", "access denied", "invalid credentials", "requested url returned error: 401", "requested url returned error: 403",
			"requested url returned error: 404", "host key verification failed", "publickey", "non-fast-forward", "[rejected]", "fetch first", "hook declined",
			"protected branch", "does not appear to be a git repository", "not a git repository", "unable to update url base", "unsupported", "certificate", "could not read from remote repository",
		];

		private static readonly string[] Transient =
		[
			"could not resolve host", "connection timed out", "operation timed out", "connection reset", "connection refused", "network is unreachable",
			"early eof", "remote end hung up", "rpc failed", "temporary failure", "broken pipe", "ssl_error_syscall",
			"requested url returned error: 5", "gnutls", "timed out", "could not connect", "no route to host", "failed to connect", "kex_exchange_identification",
			"connection closed by",
		];

		public async Task<ProcessResult> RunAsync(string[] arguments, TimeSpan timeout, CancellationToken cancellationToken, string? directory = null)
		{
			ProcessResult result;
			try
			{
				result = await runner.RunAsync(new ProcessRequest("git", [.. _prefix, .. arguments], directory ?? clone, Environment, timeout), cancellationToken);
			}
			catch (ProcessStartException exception)
			{
				throw new GitStepException($"Git could not be started: {Clean(exception.Message, repoUrl)}. Install git and check that it is on the PATH.", transient: false);
			}

			if (result.ExitCode == 0 && !result.TimedOut)
			{
				return result;
			}

			throw Failure(arguments[0] == "-c" ? CommandName(arguments) : arguments[0], result);
		}

		private static string CommandName(string[] arguments)
		{
			var index = 0;
			while (index + 1 < arguments.Length && arguments[index] == "-c")
			{
				index += 2;
			}

			return arguments[index];
		}

		private GitStepException Failure(string command, ProcessResult result)
		{
			var detail = Clean(string.Join(' ', (result.Error + " " + result.Output).Split('\n').Where(line => line.Trim().Length > 0 && !line.StartsWith("hint:", StringComparison.Ordinal)).Take(4)), repoUrl);
			if (result.TimedOut)
			{
				return new GitStepException($"git {command} timed out.", transient: true);
			}

			// Classify on the whole text. The shown detail is short, and a cause can fall outside it.
			var lower = (result.Error + " " + result.Output).ToLowerInvariant();
			if (command == "push" && (lower.Contains("non-fast-forward") || lower.Contains("[rejected]") || lower.Contains("fetch first") || lower.Contains("[remote rejected]")))
			{
				return new GitStepException($"The push was rejected: the remote branch has changes that the clone does not have, or the remote refuses the push. The tool never forces a push. Detail: {detail}", transient: false);
			}

			var transient = !NotTransient.Any(lower.Contains) && Transient.Any(lower.Contains);
			var kind = lower.Contains("authentication failed") || lower.Contains("permission denied") || lower.Contains("could not read username") || lower.Contains("terminal prompts disabled") || lower.Contains("error: 403") || lower.Contains("error: 401")
				? "Git could not sign in. Check the git credential helper or the ssh key."
				: transient ? "A network failure." : "Git failed.";
			return new GitStepException($"git {command} failed (exit code {result.ExitCode}). {kind} Detail: {detail}", transient);
		}

		/// <summary>Makes the clone ready: a clone of the repository, reset to the remote branch. Gives the branch name.</summary>
		public async Task<string> PrepareCloneAsync(CancellationToken cancellationToken)
		{
			var parent = Path.GetDirectoryName(clone)!;
			Directory.CreateDirectory(parent);
			await UseGitHubHelperAsync(parent, cancellationToken);
			if (Directory.Exists(Path.Combine(clone, ".git")))
			{
				var current = await TryAsync(["config", "--get", "remote.origin.url"], cancellationToken);
				if (current is null || current.Output.Trim() != repoUrl)
				{
					// The repository was changed. History from another repository must not reach the new one, so the clone starts again.
					DeleteTree(clone);
				}
			}

			if (!Directory.Exists(Path.Combine(clone, ".git")))
			{
				if (Directory.Exists(clone) && Directory.EnumerateFileSystemEntries(clone).Any())
				{
					throw new GitStepException($"The clone folder {clone} exists and is not a git clone. Remove it or move it away.", transient: false);
				}

				await RunAsync(["clone", "--quiet", "--", repoUrl, clone], NetworkTimeout, cancellationToken, parent);
			}

			await RunAsync(["fetch", "--quiet", "--prune", "origin"], NetworkTimeout, cancellationToken);
			var head = await TryAsync(["symbolic-ref", "--quiet", "--short", "refs/remotes/origin/HEAD"], cancellationToken);
			var branch = head is not null && head.Output.Trim() is { } name && name.StartsWith("origin/", StringComparison.Ordinal) ? name["origin/".Length..] : DefaultBranch;
			if (await TryAsync(["rev-parse", "--verify", "--quiet", $"refs/remotes/origin/{branch}"], cancellationToken) is not null)
			{
				await RunAsync(["checkout", "--quiet", "--force", "-B", branch, $"origin/{branch}"], LocalTimeout, cancellationToken);
			}
			else
			{
				// The remote has no branch yet. A commit that an earlier first push left stays; the next push sends it.
				await RunAsync(["symbolic-ref", "HEAD", $"refs/heads/{branch}"], LocalTimeout, cancellationToken);
				if (await TryAsync(["rev-parse", "--verify", "--quiet", "HEAD"], cancellationToken) is not null)
				{
					await RunAsync(["reset", "--quiet", "--hard"], LocalTimeout, cancellationToken);
				}
			}

			await RunAsync(["clean", "--quiet", "-ffdx"], LocalTimeout, cancellationToken);
			return branch;
		}

		/// <summary>
		/// For a github.com http or https URL with no credential helper in the git config, git gets the <c>gh auth git-credential</c> helper for this run only.
		/// A helper of the user (or of the system) and an ssh URL are left as they are. Nothing is written to a file.
		/// </summary>
		private async Task UseGitHubHelperAsync(string directory, CancellationToken cancellationToken)
		{
			if (!Uri.TryCreate(repoUrl, UriKind.Absolute, out var uri)
				|| (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
				|| !string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase)
				|| uri.UserInfo.Length > 0)
			{
				return;
			}

			var existing = await TryAsync(["config", "--get-urlmatch", "credential.helper", $"{uri.Scheme}://{uri.Host}"], cancellationToken, directory);
			if (existing is null || existing.Output.Trim().Length == 0)
			{
				_prefix = [.. Prefix, "-c", GitHubHelper];
			}
		}

		/// <summary>Undoes the files of one first-level folder: the folder is removed, then the tracked files of the last commit come back. A folder that is not in the last commit stays removed.</summary>
		public async Task RestoreFolderAsync(string folder, CancellationToken cancellationToken)
		{
			var path = Path.Combine(clone, folder);
			if (Directory.Exists(path))
			{
				DeleteTree(path);
			}

			await TryAsync(["checkout", "--", folder], cancellationToken);
		}

		public async Task<bool> HasUnpushedCommitsAsync(string branch, CancellationToken cancellationToken)
		{
			if (await TryAsync(["rev-parse", "--verify", "--quiet", "HEAD"], cancellationToken) is null)
			{
				return false;
			}

			if (await TryAsync(["rev-parse", "--verify", "--quiet", $"refs/remotes/origin/{branch}"], cancellationToken) is null)
			{
				return true;
			}

			return (await RunAsync(["rev-list", "--count", $"origin/{branch}..HEAD"], LocalTimeout, cancellationToken)).Output.Trim() != "0";
		}

		/// <summary>Pushes the branch with no force: the refspec has no plus sign, and the remote must accept a fast-forward.</summary>
		public async Task PushAsync(string branch, IReadOnlyList<RedactionFinding> redactions, CancellationToken cancellationToken)
		{
			try
			{
				await RunAsync(["push", "--quiet", "origin", $"HEAD:refs/heads/{branch}"], NetworkTimeout, cancellationToken);
			}
			catch (GitStepException exception)
			{
				throw new GitStepException(exception.Message, exception.Transient, redactions);
			}
		}

		// A failure that is a normal answer (a missing ref, no config key) gives null.
		private async Task<ProcessResult?> TryAsync(string[] arguments, CancellationToken cancellationToken, string? directory = null)
		{
			try
			{
				var result = await runner.RunAsync(new ProcessRequest("git", [.. _prefix, .. arguments], directory ?? clone, Environment, LocalTimeout), cancellationToken);
				return result.ExitCode == 0 && !result.TimedOut ? result : null;
			}
			catch (ProcessStartException exception)
			{
				throw new GitStepException($"Git could not be started: {Clean(exception.Message, repoUrl)}. Install git and check that it is on the PATH.", transient: false);
			}
		}

		private static void DeleteTree(string folder)
		{
			foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
			{
				File.SetAttributes(file, FileAttributes.Normal);
			}

			Directory.Delete(folder, recursive: true);
		}
	}
}
