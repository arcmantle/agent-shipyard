using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgentLogbook.Core.Processes;
using AgentLogbook.Core.Synchronize;

namespace AgentLogbook.Core.Mirror;

/// <summary>What one mirror run needs.</summary>
/// <param name="RepoUrl">The Git repository URL. It can hold credentials, so it is never shown: use <c>UserSettings.MaskRepo</c> for a display.</param>
/// <param name="CloneFolder">The persistent clone. The feature owns it: the run resets it to the remote branch.</param>
/// <param name="TenantId">The first folder level of the mirror.</param>
/// <param name="Bundle">Gives the migration bundle of the tenant. The run calls it once, before the first git step.</param>
/// <param name="TenantContent">
/// The seam for the tenant folder (<c>&lt;tenant-id&gt;/tenant/</c>). It gives the tenant-level data, or <see langword="null"/> when no source exists.
/// When it is <see langword="null"/>, or it gives <see langword="null"/>, the run does not create, change or delete the tenant folder.
/// </param>
public sealed record GitMirrorRequest(
	string RepoUrl,
	string CloneFolder,
	string TenantId,
	Func<CancellationToken, Task<MigrationBundle>> Bundle,
	Func<CancellationToken, Task<TenantArchiveContent?>>? TenantContent = null);

public enum GitMirrorOutcome
{
	/// <summary>The mirror had no change. There is no new commit.</summary>
	NoChange,

	/// <summary>One commit was made and pushed.</summary>
	Pushed,

	/// <summary>The run failed. <see cref="GitMirrorResult.Message"/> has the cause.</summary>
	Failed,

	/// <summary>Another run uses the clone. Nothing was done.</summary>
	Busy,
}

/// <summary>The result of one run. The message has no secret and no URL credentials.</summary>
/// <param name="Attempts">The number of tries, also those that failed.</param>
/// <param name="Redactions">The redactions in the mirror files: file names and detector names, never a secret.</param>
public sealed record GitMirrorResult(GitMirrorOutcome Outcome, string Message, int Attempts, IReadOnlyList<RedactionFinding> Redactions)
{
	public bool Succeeded => Outcome is GitMirrorOutcome.NoChange or GitMirrorOutcome.Pushed;
}

/// <summary>
/// Mirrors all projects of a tenant to a Git repository: one persistent clone, the folders from <see cref="TenantMirror"/> replaced as a whole,
/// secrets redacted, one commit when something changed, and a fast-forward push. The run never forces a push.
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

		MigrationBundle bundle;
		TenantArchiveContent? tenant;
		try
		{
			bundle = await request.Bundle(cancellationToken);
			tenant = request.TenantContent is null ? null : await request.TenantContent(cancellationToken);
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			return Failed($"The data to mirror could not be read: {Clean(exception.Message, request.RepoUrl)}", 0, []);
		}

		for (var attempt = 1; ; attempt++)
		{
			try
			{
				var done = await AttemptAsync(request, clone, bundle, tenant, cancellationToken);
				return done with { Attempts = attempt };
			}
			catch (GitStepException exception) when (exception.Transient && attempt <= _waits.Count)
			{
				await _delay(_waits[attempt - 1], cancellationToken);
			}
			catch (GitStepException exception)
			{
				var suffix = exception.Transient ? $" The run stopped after {attempt} tries. The next scheduled day tries again." : string.Empty;
				return Failed(exception.Message + suffix, attempt, exception.Redactions);
			}
		}
	}

	private static GitMirrorResult Failed(string message, int attempts, IReadOnlyList<RedactionFinding> redactions) =>
		new(GitMirrorOutcome.Failed, message, attempts, redactions);

	private async Task<GitMirrorResult> AttemptAsync(GitMirrorRequest request, string clone, MigrationBundle bundle, TenantArchiveContent? tenant, CancellationToken cancellationToken)
	{
		var git = new GitCommands(_runner, request.RepoUrl, clone);
		var branch = await git.PrepareCloneAsync(cancellationToken);

		TenantMirrorResult exported;
		try
		{
			exported = TenantMirror.Export(bundle, request.TenantId, clone);
			WriteTenantFolder(clone, request.TenantId, tenant);
			File.WriteAllText(Path.Combine(clone, ".gitattributes"), "* -text\n", Utf8);
		}
		catch (Exception exception) when (exception is ArchiveException or SynchronizeException or IOException or UnauthorizedAccessException)
		{
			throw new GitStepException($"The mirror files could not be written: {Clean(exception.Message, request.RepoUrl)}", transient: false);
		}

		// The records were redacted before they were written. The scan of the files is the second guard: it must find nothing in the project folders.
		List<RedactionFinding> redactions = [.. exported.Redactions, .. RedactAndCheck(Path.Combine(clone, request.TenantId), clone)];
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

		// A first push that failed leaves a commit that the remote does not have. Push it, also when this run has no change.
		if (!committed && !await git.HasUnpushedCommitsAsync(branch, cancellationToken))
		{
			return new GitMirrorResult(GitMirrorOutcome.NoChange, $"No change in {exported.ProjectIds.Count} projects. There is nothing to commit." + Summary(redactions), 1, redactions);
		}

		await git.PushAsync(branch, redactions, cancellationToken);
		return new GitMirrorResult(GitMirrorOutcome.Pushed, $"Pushed the mirror of {exported.ProjectIds.Count} projects to branch {branch}." + Summary(redactions), 1, redactions);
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

		var broken = new List<string>();
		foreach (var file in Directory.EnumerateFiles(tenantFolder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
		{
			var name = Path.GetRelativePath(clone, file).Replace('\\', '/');
			string text;
			try
			{
				text = StrictUtf8.GetString(File.ReadAllBytes(file));
			}
			catch (DecoderFallbackException)
			{
				continue; // An image or other binary file: nothing to redact.
			}

			var result = SecretRedactor.Redact(name, text);
			if (result.Changed)
			{
				File.WriteAllBytes(file, Utf8.GetBytes(result.Text));
				findings.AddRange(result.Findings);
			}

			if (result.Changed && file.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && !IsJson(result.Text))
			{
				broken.Add(name);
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
	internal static string Clean(string text, string repoUrl)
	{
		if (repoUrl.Length > 0)
		{
			text = text.Replace(repoUrl, "<repository>", StringComparison.Ordinal);
		}

		text = Credentials().Replace(text, "${scheme}***@");
		text = SecretRedactor.Redact("git-output", text).Text;
		text = Whitespace().Replace(text, " ").Trim();
		return text.Length > 300 ? text[..300] + "..." : text;
	}

	[GeneratedRegex(@"(?<scheme>[A-Za-z][A-Za-z0-9+.-]*://)[^/\s]*@")]
	private static partial Regex Credentials();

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
				result = await runner.RunAsync(new ProcessRequest("git", [.. Prefix, .. arguments], directory ?? clone, Environment, timeout), cancellationToken);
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
		private async Task<ProcessResult?> TryAsync(string[] arguments, CancellationToken cancellationToken)
		{
			try
			{
				var result = await runner.RunAsync(new ProcessRequest("git", [.. Prefix, .. arguments], clone, Environment, LocalTimeout), cancellationToken);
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
