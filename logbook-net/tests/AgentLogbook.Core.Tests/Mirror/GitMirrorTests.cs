using AgentLogbook.Core.Mirror;
using AgentLogbook.Core.RevisionLedger;
using AgentLogbook.Core.Processes;
using AgentLogbook.Core.ShipyardData;
using AgentLogbook.Core.Synchronize;
using AgentLogbook.Testing;

namespace AgentLogbook.Core.Tests.Mirror;

/// <summary>The Git mirror run against a real temporary bare repository. A wrapper around the real process runner makes network failures and a racing push.</summary>
public class GitMirrorTests
{
	private const string TenantId = "tenant-1";
	private static readonly DateTimeOffset Start = new(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);

	private sealed class FixedClock(DateTimeOffset now) : TimeProvider
	{
		public override DateTimeOffset GetUtcNow() => now;

		public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
	}

	/// <summary>
	/// The environment of every real git process of these tests: no user config, no system config, no credential helper, no prompt, and a temporary HOME.
	/// A test can then never call a credential helper of the user (for example the keychain) or reach a network.
	/// </summary>
	private static readonly string IsolatedHome = Directory.CreateTempSubdirectory("logbook-gitmirror-home-").FullName;

	[After(Class)]
	public static void DeleteIsolatedHome() => Directory.Delete(IsolatedHome, recursive: true);

	private static Dictionary<string, string?> Isolated(IReadOnlyDictionary<string, string?>? extra = null)
	{
		var environment = new Dictionary<string, string?>
		{
			["HOME"] = IsolatedHome,
			["XDG_CONFIG_HOME"] = Path.Combine(IsolatedHome, "xdg"),
			["GIT_CONFIG_NOSYSTEM"] = "1",
			["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null",
			["GIT_CONFIG_COUNT"] = "1",
			["GIT_CONFIG_KEY_0"] = "credential.helper",
			["GIT_CONFIG_VALUE_0"] = string.Empty,
			["GIT_TERMINAL_PROMPT"] = "0",
			["GCM_INTERACTIVE"] = "never",
			["GIT_ASKPASS"] = "echo",
			["SSH_ASKPASS"] = "echo",
		};
		if (extra is not null)
		{
			foreach (var (name, value) in extra)
			{
				environment[name] = value;
			}
		}

		return environment;
	}

	/// <summary>Runs the real process runner with the isolated git environment. The environment of the request wins over it only for names that the request sets.</summary>
	private sealed class IsolatedRunner : IProcessRunner
	{
		private readonly ProcessRunner _real = new();

		public Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken) =>
			_real.RunAsync(request with { Environment = Isolated(request.Environment) }, cancellationToken);
	}

	/// <summary>Runs the real git, except for the steps that a test changes.</summary>
	private sealed class ScriptedRunner(Func<ProcessRequest, int, ProcessResult?>? intercept = null, Action<ProcessRequest>? before = null) : IProcessRunner
	{
		private readonly IsolatedRunner _real = new();
		private readonly Dictionary<string, int> _counts = [];

		public List<ProcessRequest> Calls { get; } = [];

		public async Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken)
		{
			Calls.Add(request);
			var command = Command(request);
			_counts[command] = _counts.GetValueOrDefault(command) + 1;
			before?.Invoke(request);
			return intercept?.Invoke(request, _counts[command]) ?? await _real.RunAsync(request, cancellationToken);
		}

		public int Count(string command) => Calls.Count(call => Command(call) == command);

		public static string Command(ProcessRequest request)
		{
			var index = 0;
			while (index + 1 < request.Arguments.Count && request.Arguments[index] == "-c")
			{
				index += 2;
			}

			return request.Arguments[index];
		}
	}

	private sealed class AfterRunner(ScriptedRunner inner, Action<ProcessRequest> after) : IProcessRunner
	{
		public ScriptedRunner Inner { get; } = inner;

		public async Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken)
		{
			var result = await Inner.RunAsync(request, cancellationToken);
			after(request);
			return result;
		}
	}

	private sealed class Scenario : IDisposable
	{
		public string Root { get; } = Directory.CreateTempSubdirectory("logbook-gitmirror-").FullName;

		public string Bare { get; }

		public string Clone => Path.Combine(Root, "backup-repo");

		public List<TimeSpan> Delays { get; } = [];

		public Scenario() => Bare = NewBare("remote.git");

		public string NewBare(string name)
		{
			var path = Path.Combine(Root, name);
			Git(Root, "init", "--bare", "--quiet", "-b", "main", path);
			return path;
		}

		public GitMirror Mirror(IProcessRunner? runner = null) => new(runner ?? new IsolatedRunner(), new FixedClock(Start), (time, _) =>
		{
			Delays.Add(time);
			return Task.CompletedTask;
		});

		public GitMirrorRequest Request(MigrationBundle bundle, string? url = null, Func<CancellationToken, Task<TenantArchiveContent?>>? tenant = null) =>
			new(url ?? Bare, Clone, TenantId, _ => Task.FromResult(bundle), tenant);

		public void Dispose() => Directory.Delete(Root, recursive: true);

		public string Remote(string bare, params string[] args) => Git(Root, ["--git-dir", bare, .. args]);

		public int Commits(string? bare = null) => int.Parse(Remote(bare ?? Bare, "rev-list", "--count", "main").Trim(), System.Globalization.CultureInfo.InvariantCulture);

		public string[] Files(string? bare = null) => Remote(bare ?? Bare, "ls-tree", "-r", "--name-only", "main").Split('\n', StringSplitOptions.RemoveEmptyEntries);

		/// <summary>Another person pushes a commit to the remote.</summary>
		public void PushOther(string file, string content = "other\n")
		{
			var other = Path.Combine(Root, "other-" + Guid.NewGuid().ToString("N")[..6]);
			Git(Root, "clone", "--quiet", Bare, other);
			Git(other, "checkout", "--quiet", "-B", "main");
			Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(other, file))!);
			File.WriteAllText(Path.Combine(other, file), content);
			Git(other, "add", "-A");
			Git(other, "-c", "user.name=other", "-c", "user.email=other@example.com", "commit", "--quiet", "-m", "other work");
			Git(other, "push", "--quiet", "origin", "HEAD:refs/heads/main");
		}
	}

	private static string Git(string directory, params string[] args)
	{
		var result = new IsolatedRunner().RunAsync(new ProcessRequest("git", args, directory), CancellationToken.None).GetAwaiter().GetResult();
		return result.ExitCode == 0 ? result.Output : throw new InvalidOperationException($"git {string.Join(' ', args)} failed: {result.Error}");
	}

	private static MigrationBundle Fixture() => ProjectArchive.Read(ProjectArchiveFixture.Unpack()).Bundle;

	private static string Sha(string text) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));

	private static MigrationBundle WithOverride(MigrationBundle bundle, string body) => bundle with
	{
		Instructions = new MigrationInstructions([new MigrationInstructionOverride("skill/tdd", "skill", body, 1, Sha(body), "0.1.0")], [], []),
	};

	private static string ProjectId(MigrationBundle bundle) => bundle.Chains.Entities.Single(chain => chain.Head.Kind == "project").Head.Id;

	private static ProcessResult Failure(string error, bool timedOut = false) => new(timedOut ? -1 : 128, string.Empty, error, timedOut);

	private const string Token = "ghp_0123456789abcdefghijklmnopqrstuvwxyz";

	[Test]
	public async Task The_first_run_on_an_empty_remote_makes_one_commit_with_the_expected_layout_and_a_second_run_with_no_change_makes_none()
	{
		using var scenario = new Scenario();
		var bundle = Fixture();
		var mirror = scenario.Mirror();

		var first = await mirror.RunAsync(scenario.Request(bundle), CancellationToken.None);
		var files = scenario.Files();
		var second = await mirror.RunAsync(scenario.Request(bundle), CancellationToken.None);

		await Assert.That(first.Outcome).IsEqualTo(GitMirrorOutcome.Pushed);
		await Assert.That(first.Message).Contains("main");
		await Assert.That(files).Contains(".gitattributes");
		await Assert.That(files).Contains($"{TenantId}/projects/{ProjectId(bundle)}/manifest.json");
		await Assert.That(files.All(file => file == ".gitattributes" || file.StartsWith($"{TenantId}/projects/{ProjectId(bundle)}/", StringComparison.Ordinal))).IsTrue();
		await Assert.That(second.Outcome).IsEqualTo(GitMirrorOutcome.NoChange);
		await Assert.That(scenario.Commits()).IsEqualTo(1);
		await Assert.That(scenario.Remote(scenario.Bare, "log", "-1", "--format=%an <%ae> | %s")).IsEqualTo("Agent Logbook <agent-logbook@localhost> | Agent Logbook mirror 2026-12-16 12:00:00Z\n");
		await Assert.That(File.ReadAllText(Path.Combine(scenario.Clone, ".gitattributes"))).IsEqualTo("* -text\n");
	}

	[Test]
	public async Task A_changed_project_is_a_second_commit_and_a_file_that_vanished_is_deleted()
	{
		using var scenario = new Scenario();
		var mirror = scenario.Mirror();
		var bundle = Fixture();
		await mirror.RunAsync(scenario.Request(WithOverride(bundle, "My override\n")), CancellationToken.None);
		var overrideFile = scenario.Files().Single(file => file.Contains("/instructions/", StringComparison.Ordinal) && file.EndsWith(".md", StringComparison.Ordinal));

		var result = await mirror.RunAsync(scenario.Request(bundle), CancellationToken.None);

		await Assert.That(result.Outcome).IsEqualTo(GitMirrorOutcome.Pushed);
		await Assert.That(scenario.Commits()).IsEqualTo(2);
		await Assert.That(scenario.Files()).DoesNotContain(overrideFile);
	}

	[Test]
	public async Task A_remote_with_history_gets_the_mirror_on_top_of_it()
	{
		using var scenario = new Scenario();
		scenario.PushOther("readme.txt");

		var result = await scenario.Mirror().RunAsync(scenario.Request(Fixture()), CancellationToken.None);

		await Assert.That(result.Outcome).IsEqualTo(GitMirrorOutcome.Pushed);
		await Assert.That(scenario.Commits()).IsEqualTo(2);
		await Assert.That(scenario.Files()).Contains("readme.txt");
		await Assert.That(scenario.Files()).Contains(".gitattributes");
	}

	[Test]
	public async Task A_rejected_push_fails_with_the_cause_does_not_retry_and_never_forces()
	{
		using var scenario = new Scenario();
		scenario.PushOther("readme.txt");
		var mirror = scenario.Mirror(new ScriptedRunner(before: request =>
		{
			// Someone pushes between our fetch and our push.
			if (ScriptedRunner.Command(request) == "push")
			{
				scenario.PushOther("raced.txt");
			}
		}));
		var head = scenario.Remote(scenario.Bare, "rev-parse", "main");

		var result = await mirror.RunAsync(scenario.Request(Fixture()), CancellationToken.None);

		await Assert.That(result.Outcome).IsEqualTo(GitMirrorOutcome.Failed);
		await Assert.That(result.Message).Contains("rejected").And.Contains("never forces");
		await Assert.That(result.Attempts).IsEqualTo(1);
		await Assert.That(scenario.Delays).IsEmpty();
		await Assert.That(scenario.Files()).Contains("raced.txt");
		await Assert.That(scenario.Files()).DoesNotContain(".gitattributes");
		await Assert.That(scenario.Remote(scenario.Bare, "merge-base", "--is-ancestor", head.Trim(), "main")).IsEqualTo(string.Empty);
	}

	[Test]
	public async Task A_transient_failure_is_retried_with_growing_waits_and_the_run_then_succeeds_with_one_commit()
	{
		using var scenario = new Scenario();
		var runner = new ScriptedRunner((request, count) => ScriptedRunner.Command(request) == "push" && count <= 2
			? Failure("fatal: unable to access 'https://example.com/r.git/': Could not resolve host: example.com")
			: null);

		var result = await scenario.Mirror(runner).RunAsync(scenario.Request(Fixture()), CancellationToken.None);

		await Assert.That(result.Outcome).IsEqualTo(GitMirrorOutcome.Pushed);
		await Assert.That(result.Attempts).IsEqualTo(3);
		await Assert.That(scenario.Delays).IsEquivalentTo(GitMirror.DefaultRetryWaits.Take(2));
		await Assert.That(scenario.Commits()).IsEqualTo(1);
	}

	[Test]
	public async Task The_progress_steps_of_a_run_with_two_projects_come_in_order_with_the_project_names()
	{
		using var scenario = new Scenario();
		var bundle = TenantMirrorTests.Tenant();
		var titles = bundle.Chains.Entities.Where(chain => chain.Head.Kind == "project").OrderBy(chain => chain.Head.Id, StringComparer.Ordinal).Select(chain => chain.Head.Title).ToList();
		var steps = new List<string>();

		var result = await scenario.Mirror().RunAsync(scenario.Request(bundle) with { Progress = steps.Add }, CancellationToken.None);

		await Assert.That(result.Outcome).IsEqualTo(GitMirrorOutcome.Pushed);
		await Assert.That(titles.Count).IsEqualTo(2);
		await Assert.That(steps.SequenceEqual(
			[
				"Reading the data",
				$"Reading project 1 of 2: {titles[0]}",
				$"Reading project 2 of 2: {titles[1]}",
				"Cloning or fetching the repository",
				"Writing files",
				"Writing project 1 of 2",
				"Writing project 2 of 2",
				"Redacting secrets",
				"Committing",
				"Pushing (attempt 1)",
			])).IsTrue().Because(string.Join(" | ", steps));
	}

	[Test]
	public async Task A_retry_is_a_step_and_no_step_holds_the_credentials_of_the_repository_url()
	{
		using var scenario = new Scenario();
		var url = "https://alice:" + Token + "@example.com/me/repo.git";
		var runner = new ScriptedRunner((request, count) => ScriptedRunner.Command(request) == "clone" && count <= 1
			? Failure($"fatal: unable to access '{url}/': Could not resolve host: example.com")
			: ScriptedRunner.Command(request) == "clone" ? Failure("fatal: repository not found") : null);
		var steps = new List<string>();

		var result = await scenario.Mirror(runner).RunAsync(scenario.Request(Fixture(), url) with { Progress = steps.Add }, CancellationToken.None);

		await Assert.That(result.Outcome).IsEqualTo(GitMirrorOutcome.Failed);
		await Assert.That(steps).Contains("Network error, retry in 5 s (attempt 2 of 4)");
		await Assert.That(steps.Count(step => step == "Cloning or fetching the repository")).IsEqualTo(2);
		await Assert.That(steps.Any(step => step.Contains(Token, StringComparison.Ordinal) || step.Contains("alice", StringComparison.Ordinal) || step.Contains("example.com", StringComparison.Ordinal))).IsFalse();
	}

	[Test]
	public async Task A_progress_callback_that_throws_does_not_change_the_result()
	{
		using var scenario = new Scenario();

		var result = await scenario.Mirror().RunAsync(scenario.Request(Fixture()) with { Progress = _ => throw new InvalidOperationException("display broke") }, CancellationToken.None);

		await Assert.That(result.Outcome).IsEqualTo(GitMirrorOutcome.Pushed);
	}

	[Test]
	public async Task A_transient_failure_stops_after_three_retries()
	{
		using var scenario = new Scenario();
		var runner = new ScriptedRunner((request, _) => ScriptedRunner.Command(request) == "push" ? Failure("error: RPC failed; curl 56 Connection reset by peer") : null);

		var result = await scenario.Mirror(runner).RunAsync(scenario.Request(Fixture()), CancellationToken.None);

		await Assert.That(result.Outcome).IsEqualTo(GitMirrorOutcome.Failed);
		await Assert.That(result.Attempts).IsEqualTo(4);
		await Assert.That(runner.Count("push")).IsEqualTo(4);
		await Assert.That(scenario.Delays.SequenceEqual(GitMirror.DefaultRetryWaits)).IsTrue();
		await Assert.That(GitMirror.DefaultRetryWaits.Zip(GitMirror.DefaultRetryWaits.Skip(1)).All(pair => pair.First < pair.Second)).IsTrue();
		await Assert.That(result.Message).Contains("next scheduled day");
	}

	[Test]
	[Arguments("fatal: unable to access 'https://x/r.git/': Could not resolve host: x", false, true)]
	[Arguments("fatal: unable to access 'https://x/r.git/': Connection timed out after 300 ms", false, true)]
	[Arguments("", true, true)]
	[Arguments("git@x: Permission denied (publickey).\nfatal: Could not read from remote repository.", false, false)]
	[Arguments("remote: Invalid username or password.\nfatal: Authentication failed for 'https://x/r.git/'", false, false)]
	[Arguments("fatal: unable to access 'https://x/r.git/': The requested URL returned error: 403", false, false)]
	[Arguments("fatal: could not read Username for 'https://x': terminal prompts disabled", false, false)]
	[Arguments("fatal: repository 'https://x/r.git/' not found", false, false)]
	public async Task Only_network_failures_and_timeouts_are_tried_again(string error, bool timedOut, bool retried)
	{
		using var scenario = new Scenario();
		var runner = new ScriptedRunner((request, _) => ScriptedRunner.Command(request) == "fetch" ? Failure(error, timedOut) : null);
		// A clone exists, so the failing step is the fetch.
		Git(scenario.Root, "clone", "--quiet", scenario.Bare, scenario.Clone);

		var result = await scenario.Mirror(runner).RunAsync(scenario.Request(Fixture()), CancellationToken.None);

		await Assert.That(result.Outcome).IsEqualTo(GitMirrorOutcome.Failed);
		await Assert.That(result.Attempts).IsEqualTo(retried ? 4 : 1);
	}

	[Test]
	public async Task A_failure_message_has_no_url_credentials_and_no_secret()
	{
		using var scenario = new Scenario();
		var url = "https://alice:s3cr3tpass@example.com/me/repo.git";
		var runner = new ScriptedRunner((request, _) => ScriptedRunner.Command(request) == "clone"
			? Failure($"fatal: unable to access '{url}/': Authentication failed for '{url}' token={Token} via https://bob:otherpass@mirror.example.com/x.git")
			: null);

		var result = await scenario.Mirror(runner).RunAsync(scenario.Request(Fixture(), url), CancellationToken.None);

		await Assert.That(result.Outcome).IsEqualTo(GitMirrorOutcome.Failed);
		await Assert.That(result.Message).DoesNotContain("s3cr3tpass").And.DoesNotContain(Token).And.DoesNotContain("alice").And.DoesNotContain("otherpass");
		await Assert.That(result.Message).Contains("could not sign in");
	}

	[Test]
	public async Task Git_runs_with_no_prompt_and_the_repository_URL_comes_after_a_double_dash()
	{
		using var scenario = new Scenario();
		var runner = new ScriptedRunner();

		await scenario.Mirror(runner).RunAsync(scenario.Request(Fixture()), CancellationToken.None);

		await Assert.That(runner.Calls.All(call => call.Environment!["GIT_TERMINAL_PROMPT"] == "0" && call.Environment["GCM_INTERACTIVE"] == "never" && call.Timeout is not null)).IsTrue();
		await Assert.That(runner.Calls.All(call => call.Arguments.Take(2).SequenceEqual(NoCredentialPrompt))).IsTrue();
		var clone = runner.Calls.First(call => ScriptedRunner.Command(call) == "clone").Arguments;
		await Assert.That(clone.ToList().IndexOf("--")).IsEqualTo(clone.ToList().IndexOf(scenario.Bare) - 1);
	}

	[Test]
	public async Task Redaction_removes_a_secret_from_the_committed_files_and_reports_file_and_detector_only()
	{
		using var scenario = new Scenario();
		var bundle = WithOverride(Fixture(), $"My override\nkey {Token}\n");

		var result = await scenario.Mirror().RunAsync(scenario.Request(bundle), CancellationToken.None);

		await Assert.That(result.Outcome).IsEqualTo(GitMirrorOutcome.Pushed);
		var committed = string.Join('\n', scenario.Files().Select(file => scenario.Remote(scenario.Bare, "show", $"main:{file}")));
		await Assert.That(committed).DoesNotContain(Token).And.Contains("[REDACTED:github-token]");
		await Assert.That(result.Redactions.Count).IsGreaterThan(0);
		await Assert.That(result.Redactions.All(finding => finding.DetectorName == "github-token" && finding.FileName.StartsWith("instruction override", StringComparison.Ordinal))).IsTrue();
		await Assert.That(result.Message).DoesNotContain(Token);
	}

	[Test]
	public async Task A_secret_in_a_JSON_text_of_the_tenant_section_is_redacted_in_the_model_so_the_JSON_stays_valid_and_the_run_pushes()
	{
		using var scenario = new Scenario();
		// A JSON text inside a JSON file: the unquoted-value rule eats the backslash that escapes the closing quote. The model is redacted before the file is written, so the file stays valid.
		var script = new ArchiveCanvasScript("9d1f3c1e-0000-4000-8000-000000000001", "Script", "script", "{\"note\":\"token=abcdefgh12345678\"}", "export default 1;\n", false, "2026-01-01T00:00:00.000Z", "2026-01-01T00:00:00.000Z");
		var tenant = new TenantArchiveContent([], [script], [], [], [], []);

		var result = await scenario.Mirror().RunAsync(scenario.Request(Fixture(), tenant: _ => Task.FromResult<TenantArchiveContent?>(tenant)), CancellationToken.None);

		await Assert.That(result.Outcome).IsEqualTo(GitMirrorOutcome.Pushed).Because(result.Message);
		await Assert.That(result.Message).DoesNotContain("abcdefgh12345678");
		await Assert.That(result.Redactions.Any(finding => finding.FileName.StartsWith("canvas script", StringComparison.Ordinal))).IsTrue();
		await Assert.That(scenario.Remote(scenario.Bare, "show", $"main:{TenantId}/tenant/tenant.json")).DoesNotContain("abcdefgh12345678");
	}

	[Test]
	public async Task The_file_scan_guard_stops_the_run_before_any_commit_when_redaction_would_break_a_JSON_file_and_names_the_file_only()
	{
		// The model redaction now covers every text field of the tenant section, so no record field can reach this guard. The guard is tested with a scripted case:
		// a JSON file that the mirror did not write (a stray file in the tenant folder of the clone) holds a secret where redaction makes the JSON invalid.
		using var scenario = new Scenario();
		var bundle = Fixture();
		var first = await scenario.Mirror().RunAsync(scenario.Request(bundle), CancellationToken.None);
		var stray = Path.Combine(scenario.Clone, TenantId, "tenant", "stray.json");
		// The stray file appears after each git step, so the last step before the scan (which resets the clone) does not remove it.
		var runner = new AfterRunner(new ScriptedRunner(), _ =>
		{
			Directory.CreateDirectory(Path.GetDirectoryName(stray)!);
			File.WriteAllText(stray, $"{{\"key\": {Token}}}");
		});

		var result = await scenario.Mirror(runner).RunAsync(scenario.Request(bundle), CancellationToken.None);

		await Assert.That(first.Outcome).IsEqualTo(GitMirrorOutcome.Pushed);
		await Assert.That(result.Outcome).IsEqualTo(GitMirrorOutcome.Failed);
		await Assert.That(result.Message).Contains("Redaction broke the JSON").And.Contains($"{TenantId}/tenant/stray.json");
		await Assert.That(result.Message).DoesNotContain(Token).And.DoesNotContain("REDACTED");
		await Assert.That(runner.Inner.Count("commit")).IsEqualTo(0);
		await Assert.That(runner.Inner.Count("push")).IsEqualTo(0);
		await Assert.That(scenario.Commits()).IsEqualTo(1);
	}

	[Test]
	public async Task A_second_run_at_the_same_time_does_nothing_and_a_dirty_clone_is_reset()
	{
		using var scenario = new Scenario();
		var bundle = Fixture();
		scenario.PushOther("readme.txt");
		await scenario.Mirror().RunAsync(scenario.Request(bundle), CancellationToken.None);
		var manifest = Path.Combine(scenario.Clone, TenantId, "projects", ProjectId(bundle), "manifest.json");
		File.WriteAllText(manifest, "edited by hand");
		// A hand edit of a file that the remote changes later: a checkout without force would stop here.
		File.WriteAllText(Path.Combine(scenario.Clone, "readme.txt"), "local edit\n");
		scenario.PushOther("readme.txt", "remote edit\n");
		File.WriteAllText(Path.Combine(scenario.Clone, "stray.txt"), "stray");

		GitMirrorResult busy;
		using (new FileStream(scenario.Clone + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
		{
			busy = await scenario.Mirror(new ScriptedRunner()).RunAsync(scenario.Request(bundle), CancellationToken.None);
		}

		var again = await scenario.Mirror().RunAsync(scenario.Request(bundle), CancellationToken.None);

		await Assert.That(busy.Outcome).IsEqualTo(GitMirrorOutcome.Busy);
		await Assert.That(File.ReadAllText(manifest)).IsNotEqualTo("edited by hand");
		await Assert.That(File.Exists(Path.Combine(scenario.Clone, "stray.txt"))).IsFalse();
		await Assert.That(again.Outcome).IsEqualTo(GitMirrorOutcome.NoChange);
		await Assert.That(File.ReadAllText(Path.Combine(scenario.Clone, "readme.txt"))).IsEqualTo("remote edit\n");
		await Assert.That(scenario.Commits()).IsEqualTo(3);
	}

	[Test]
	public async Task A_changed_repository_URL_starts_a_new_clone_and_leaves_the_old_remote_alone()
	{
		using var scenario = new Scenario();
		var other = scenario.NewBare("other.git");
		var bundle = Fixture();
		await scenario.Mirror().RunAsync(scenario.Request(bundle), CancellationToken.None);

		var result = await scenario.Mirror().RunAsync(scenario.Request(bundle, other), CancellationToken.None);

		await Assert.That(result.Outcome).IsEqualTo(GitMirrorOutcome.Pushed);
		await Assert.That(scenario.Commits(other)).IsEqualTo(1);
		await Assert.That(scenario.Commits()).IsEqualTo(1);
	}

	[Test]
	public async Task The_tenant_folder_is_written_only_when_the_seam_gives_content_and_is_kept_when_it_gives_none()
	{
		using var scenario = new Scenario();
		var bundle = Fixture();
		await scenario.Mirror().RunAsync(scenario.Request(bundle), CancellationToken.None);
		var without = scenario.Files();

		await scenario.Mirror().RunAsync(scenario.Request(bundle, tenant: _ => Task.FromResult<TenantArchiveContent?>(new TenantArchiveContent([], [], [], [], [], []))), CancellationToken.None);
		var with = scenario.Files();
		var kept = await scenario.Mirror().RunAsync(scenario.Request(bundle, tenant: _ => Task.FromResult<TenantArchiveContent?>(null)), CancellationToken.None);

		await Assert.That(without.Any(file => file.StartsWith($"{TenantId}/tenant/", StringComparison.Ordinal))).IsFalse();
		await Assert.That(with).Contains($"{TenantId}/tenant/tenant.json");
		await Assert.That(kept.Outcome).IsEqualTo(GitMirrorOutcome.NoChange);
	}

	[Test]
	public async Task A_password_with_an_at_sign_in_a_URL_is_masked_to_the_last_at_sign()
	{
		using var scenario = new Scenario();
		var runner = new ScriptedRunner((request, _) => ScriptedRunner.Command(request) == "clone" ? Failure("fatal: unable to access \x27https://u:p@ss@other.example.com/x.git\x27: Authentication failed") : null);

		var result = await scenario.Mirror(runner).RunAsync(scenario.Request(Fixture()), CancellationToken.None);

		await Assert.That(result.Message).DoesNotContain("ss@").And.DoesNotContain("p@").And.Contains("***@other.example.com");
	}

	[Test]
	public async Task A_failure_is_classified_on_the_whole_output_not_on_the_short_detail_in_the_message()
	{
		using var scenario = new Scenario();
		// The first four lines look like a network failure. The cause that decides is on line 5, outside the detail.
		var error = string.Join('\n', Enumerable.Repeat("fatal: Connection timed out", 4)) + "\nremote: Permission denied (publickey).";
		var runner = new ScriptedRunner((request, _) => ScriptedRunner.Command(request) == "clone" ? Failure(error) : null);

		var result = await scenario.Mirror(runner).RunAsync(scenario.Request(Fixture()), CancellationToken.None);

		await Assert.That(result.Attempts).IsEqualTo(1);
		await Assert.That(result.Message).DoesNotContain("Permission denied");
	}

	[Test]
	public async Task The_cause_in_a_message_is_one_line_and_at_most_300_characters()
	{
		using var scenario = new Scenario();
		var error = "fatal:\tbad   thing\r\n\r\nsecond\tline" + new string('x', 1000);
		var runner = new ScriptedRunner((request, _) => ScriptedRunner.Command(request) == "clone" ? Failure(error) : null);

		var result = await scenario.Mirror(runner).RunAsync(scenario.Request(Fixture()), CancellationToken.None);

		var detail = result.Message[(result.Message.IndexOf("Detail: ", StringComparison.Ordinal) + "Detail: ".Length)..];
		await Assert.That(detail).StartsWith("fatal: bad thing second line");
		await Assert.That(detail.Any(character => char.IsWhiteSpace(character) && character != ' ') || detail.Contains("  ")).IsFalse();
		await Assert.That(detail.Length).IsEqualTo(303);
		await Assert.That(detail).EndsWith("...");
	}

	[Test]
	public async Task A_JSON_file_that_redaction_did_not_change_does_not_fail_the_run()
	{
		using var scenario = new Scenario();
		scenario.PushOther($"{TenantId}/notes.json", "not json at all\n");

		var result = await scenario.Mirror().RunAsync(scenario.Request(Fixture()), CancellationToken.None);

		await Assert.That(result.Outcome).IsEqualTo(GitMirrorOutcome.Pushed);
		await Assert.That(scenario.Files()).Contains($"{TenantId}/notes.json");
	}

	[Test]
	public async Task A_clone_folder_that_is_not_a_git_clone_is_named_in_the_message()
	{
		using var scenario = new Scenario();
		Directory.CreateDirectory(scenario.Clone);
		File.WriteAllText(Path.Combine(scenario.Clone, "mine.txt"), "x");

		var result = await scenario.Mirror().RunAsync(scenario.Request(Fixture()), CancellationToken.None);

		await Assert.That(result.Outcome).IsEqualTo(GitMirrorOutcome.Failed);
		await Assert.That(result.Message).Contains(scenario.Clone).And.Contains("not a git clone");
		await Assert.That(File.Exists(Path.Combine(scenario.Clone, "mine.txt"))).IsTrue();
	}

	private static readonly string[] NoCredentialPrompt = ["-c", "credential.interactive=never"];

	private const string TitleSecret = "ghp_0123456789abcdefghijklmnopqrstuvwxyz";
	private const string TitleSecretTwo = "sk-abcdefghijklmnopqrstuvwx1234";

	// An issue (or other entity) with one revision gets a new title. The head hash and the baseline delta follow, so the bundle stays valid.
	private static MigrationBundle WithSecretTitle(MigrationBundle bundle)
	{
		var chain = bundle.Chains.Entities.First(item => item.Head.Kind == "issue" && item.Deltas.Count == 1);
		var head = chain.Head with { Title = $"Rotate {TitleSecret} and {TitleSecretTwo} now" };
		head = head with { ContentHash = ProjectBundle.HeadHash(head) };
		var patch = ReverseFieldPatch.Create(ProjectBundle.EntityState(head), ProjectBundle.EntityState(head), ReversePatchRegistry.For(RevisionPatchRecordKind.Entity));
		var delta = chain.Deltas[0] with { PatchFormat = patch.PatchFormat, ReversePatch = patch.ReversePatch };
		return bundle with { Chains = bundle.Chains with { Entities = [.. bundle.Chains.Entities.Select(item => item.Head.Id == head.Id ? new CanonicalEntityChain(head, [delta]) : item)] } };
	}

	[Test]
	public async Task A_secret_in_a_title_or_an_instruction_key_does_not_reach_a_file_name_or_the_git_history_in_any_form()
	{
		using var scenario = new Scenario();
		var bundle = WithSecretTitle(Fixture());
		bundle = bundle with { Instructions = new MigrationInstructions([new MigrationInstructionOverride($"skill/{TitleSecret}", "skill", "Body\n", 1, Sha("Body\n"), "0.1.0")], [], []) };

		var result = await scenario.Mirror().RunAsync(scenario.Request(bundle), CancellationToken.None);

		await Assert.That(result.Outcome).IsEqualTo(GitMirrorOutcome.Pushed);
		var everything = scenario.Remote(scenario.Bare, "log", "-p", "--all") + "\n" + scenario.Remote(scenario.Bare, "ls-tree", "-r", "main") + "\n" + string.Join('\n', result.Redactions.Select(finding => finding.FileName));
		foreach (var secret in new[] { TitleSecret, TitleSecretTwo })
		{
			foreach (var form in new[] { secret, secret.ToLowerInvariant(), secret.Replace('_', '-').ToLowerInvariant(), secret[4..], secret[4..].ToLowerInvariant() })
			{
				await Assert.That(everything).DoesNotContain(form);
			}
		}

		await Assert.That(scenario.Files().Any(file => file.Contains("--rotate-redacted-github-token-and-redacted-api-key-now.md", StringComparison.Ordinal))).IsTrue();
		await Assert.That(scenario.Files().Any(file => file.Contains("/instructions/", StringComparison.Ordinal) && file.Contains("redacted-github-token--", StringComparison.Ordinal))).IsTrue();
	}

	// The oldest revision of an issue has a secret. The head has none: only the history carries it.
	private static MigrationBundle WithSecretInOldRevision(MigrationBundle bundle)
	{
		var chain = bundle.Chains.Entities.First(item => item.Head.Kind == "issue" && item.Deltas.Count == 1);
		var old = ProjectBundle.EntityState(chain.Head);
		old["body"] = $"Old body with {TitleSecret} inside\n";
		var head = chain.Head with { Revision = 2, UpdatedAt = "2026-02-01T00:00:00.000Z" };
		head = head with { ContentHash = ProjectBundle.HeadHash(head) };
		var registry = ReversePatchRegistry.For(RevisionPatchRecordKind.Entity);
		var back = ReverseFieldPatch.Create(ProjectBundle.EntityState(head), old, registry);
		var baseline = ReverseFieldPatch.Create(old, old, registry);
		var first = chain.Deltas[0] with { PatchFormat = baseline.PatchFormat, ReversePatch = baseline.ReversePatch };
		var second = first with { Id = "5b0f6f0e-6c52-4d1a-8a5b-0a0a0a0a0a0a", Revision = 2, PatchFormat = back.PatchFormat, ReversePatch = back.ReversePatch };
		return bundle with { Chains = bundle.Chains with { Entities = [.. bundle.Chains.Entities.Select(item => item.Head.Id == head.Id ? new CanonicalEntityChain(head, [first, second]) : item)] } };
	}

	// Every string in a JSON text that looks like base64 is decoded, so a secret in a reverse patch is found too.
	private static string WithDecodedBase64(string json)
	{
		var text = new System.Text.StringBuilder(json);
		void Walk(System.Text.Json.Nodes.JsonNode? node)
		{
			switch (node)
			{
				case System.Text.Json.Nodes.JsonObject obj:
					foreach (var (_, child) in obj) Walk(child);
					break;
				case System.Text.Json.Nodes.JsonArray array:
					foreach (var child in array) Walk(child);
					break;
				case System.Text.Json.Nodes.JsonValue value when value.TryGetValue<string>(out var item) && item.Length >= 8:
					var buffer = new byte[item.Length];
					if (Convert.TryFromBase64String(item, buffer, out var count))
					{
						text.Append('\n').Append(System.Text.Encoding.UTF8.GetString(buffer, 0, count));
					}

					break;
			}
		}

		Walk(System.Text.Json.Nodes.JsonNode.Parse(json));
		return text.ToString();
	}

	[Test]
	public async Task A_secret_in_an_old_revision_is_not_in_the_pushed_tree_the_history_or_any_decoded_reverse_patch()
	{
		using var scenario = new Scenario();
		var bundle = WithSecretInOldRevision(Fixture());
		var structure = $"{TenantId}/projects/{ProjectId(bundle)}/structure.json";

		var result = await scenario.Mirror().RunAsync(scenario.Request(bundle), CancellationToken.None);

		await Assert.That(result.Outcome).IsEqualTo(GitMirrorOutcome.Pushed);
		var decoded = WithDecodedBase64(scenario.Remote(scenario.Bare, "show", $"main:{structure}"));
		var everything = scenario.Remote(scenario.Bare, "log", "-p", "--all") + "\n" + decoded;
		await Assert.That(everything).DoesNotContain(TitleSecret).And.DoesNotContain(TitleSecret[4..]);
		await Assert.That(decoded).Contains("[REDACTED:github-token]");
	}

	[Test]
	public async Task A_mirror_folder_with_redactions_in_the_head_and_in_old_revisions_is_read_back_with_a_valid_history_and_a_second_run_gives_no_commit()
	{
		using var scenario = new Scenario();
		var bundle = WithSecretInOldRevision(WithSecretTitle(Fixture()));
		bundle = bundle with { Instructions = new MigrationInstructions([new MigrationInstructionOverride("skill/tdd", "skill", $"key {TitleSecret}\n", 1, Sha($"key {TitleSecret}\n"), "0.1.0")], [], []) };
		var mirror = scenario.Mirror();

		var first = await mirror.RunAsync(scenario.Request(bundle), CancellationToken.None);
		var second = await mirror.RunAsync(scenario.Request(bundle), CancellationToken.None);
		var archive = ProjectArchive.Read(Path.Combine(scenario.Clone, TenantId, "projects", ProjectId(bundle)));

		await Assert.That(first.Outcome).IsEqualTo(GitMirrorOutcome.Pushed);
		await Assert.That(second.Outcome).IsEqualTo(GitMirrorOutcome.NoChange);
		await Assert.That(scenario.Commits()).IsEqualTo(1);
		await Assert.That(first.Redactions.All(finding => !finding.FileName.Contains(TitleSecret, StringComparison.Ordinal))).IsTrue();
		await Assert.That(archive.EditedReferences).IsEmpty();
		await Assert.That(archive.Bundle.Chains.Entities.Any(chain => chain.Head.Title == "Rotate [REDACTED:github-token] and [REDACTED:api-key] now")).IsTrue();
		await Assert.That(archive.Bundle.Instructions.Overrides.Single().Body).IsEqualTo("key [REDACTED:github-token]\n");
		await Assert.That(archive.Bundle.Chains.Entities.Single(chain => chain.Deltas.Count == 2).Deltas.Count).IsEqualTo(2);
	}

	[Test]
	public async Task A_mirror_folder_with_a_redacted_instruction_key_is_still_read_back_by_its_own_manifest_paths()
	{
		using var scenario = new Scenario();
		var bundle = Fixture() with { Instructions = new MigrationInstructions([new MigrationInstructionOverride($"skill/{TitleSecret}", "skill", "Body\n", 1, Sha("Body\n"), "0.1.0")], [], []) };
		await scenario.Mirror().RunAsync(scenario.Request(bundle), CancellationToken.None);

		var archive = ProjectArchive.Read(Path.Combine(scenario.Clone, TenantId, "projects", ProjectId(bundle)));

		await Assert.That(archive.Bundle.Instructions.Overrides.Single().Body).IsEqualTo("Body\n");
		await Assert.That(archive.Bundle.Instructions.Overrides.Single().ItemKey).Contains("[REDACTED:github-token]");
	}

	private const string SecretA = "ghp_aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
	private const string SecretB = "ghp_bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
	private const string SecretC = "ghp_cccccccccccccccccccccccccccccccccccc";

	private static MigrationBundle WithClashingKeys(MigrationBundle bundle, bool shuffled)
	{
		static string Body(string name) => $"Body of {name}\n";
		List<MigrationInstructionOverride> overrides = [.. new[] { SecretA, SecretB, SecretC }.Select(key => new MigrationInstructionOverride($"skill/{key}", "skill", Body("o" + key[4]), 1, Sha(Body("o" + key[4])), "0.1.0"))];
		List<MigrationInstructionFragment> fragments = [.. new[] { SecretA, SecretB }.Select(key => new MigrationInstructionFragment($"personal/{key}", 1, Body("f" + key[4]), Sha(Body("f" + key[4])), false))];
		// Two revisions of one key are one record family. They must stay together, and the other key must not join them.
		List<MigrationInstructionHistoryEntry> history =
		[
			new($"skill/{SecretA}", 1, "skill", Body("h1a"), Sha(Body("h1a")), "0.1.0", false),
			new($"skill/{SecretA}", 2, "skill", Body("h2a"), Sha(Body("h2a")), "0.1.0", false),
			new($"skill/{SecretB}", 1, "skill", Body("h1b"), Sha(Body("h1b")), "0.1.0", false),
		];
		if (shuffled)
		{
			overrides.Reverse();
			fragments.Reverse();
			history.Reverse();
		}

		return bundle with { Instructions = new MigrationInstructions(overrides, fragments, history) };
	}

	[Test]
	public async Task Instruction_keys_that_clash_after_redaction_keep_every_body_read_back_and_give_the_same_files_for_shuffled_input()
	{
		using var scenario = new Scenario();
		var mirror = scenario.Mirror();
		var first = await mirror.RunAsync(scenario.Request(WithClashingKeys(Fixture(), shuffled: false)), CancellationToken.None);
		var folder = Path.Combine(scenario.Clone, TenantId, "projects", ProjectId(Fixture()));
		var archive = ProjectArchive.Read(folder);
		var again = await mirror.RunAsync(scenario.Request(WithClashingKeys(Fixture(), shuffled: true)), CancellationToken.None);

		await Assert.That(first.Outcome).IsEqualTo(GitMirrorOutcome.Pushed);
		await Assert.That(again.Outcome).IsEqualTo(GitMirrorOutcome.NoChange);
		static string Sorted(IEnumerable<string> values) => string.Join('|', values.Order(StringComparer.Ordinal));
		var instructions = archive.Bundle.Instructions;
		await Assert.That(Sorted(instructions.Overrides.Select(item => item.ItemKey))).IsEqualTo("skill/[REDACTED:github-token]|skill/[REDACTED:github-token]~2|skill/[REDACTED:github-token]~3");
		await Assert.That(Sorted(instructions.Overrides.Select(item => item.Body))).IsEqualTo("Body of oa\n|Body of ob\n|Body of oc\n");
		await Assert.That(Sorted(instructions.PersonalFragments.Select(item => item.Body))).IsEqualTo("Body of fa\n|Body of fb\n");
		await Assert.That(Sorted(instructions.History.Select(item => item.Body))).IsEqualTo("Body of h1a\n|Body of h1b\n|Body of h2a\n");
		// A is the first key in the ordinal order of the originals, so it keeps the plain name in all three sets.
		await Assert.That(archive.Bundle.Instructions.History.Where(item => item.Body.StartsWith("Body of h", StringComparison.Ordinal) && item.Body.EndsWith("a\n", StringComparison.Ordinal)).Select(item => item.ItemKey).Distinct().Single()).IsEqualTo("skill/[REDACTED:github-token]");
		var history = scenario.Remote(scenario.Bare, "log", "-p", "--all");
		foreach (var secret in new[] { SecretA, SecretB, SecretC })
		{
			await Assert.That(history.Contains(secret[4..], StringComparison.Ordinal)).IsFalse();
		}
	}

	[Test]
	public async Task The_result_of_a_run_is_saved_for_status_with_its_time_and_a_damaged_last_result_does_not_stop_the_run()
	{
		using var scenario = new Scenario();
		var folder = ShipyardLogbookFolder.Resolve(name => name == ShipyardLogbookFolder.HomeVariable ? Path.Combine(scenario.Root, "home") : null, scenario.Root);
		folder.EnsureExists();
		File.WriteAllText(folder.UserSettingsFile, "{\"backupGitLastResult\": 5}");
		var settings = new UserSettings(folder);
		var clock = new FixedClock(Start);

		var ok = await GitMirrorRecorder.RunAsync(scenario.Mirror(), scenario.Request(Fixture()), settings, clock, CancellationToken.None);
		var saved = settings.BackupGitLastResult!;
		var failed = await GitMirrorRecorder.RunAsync(scenario.Mirror(), scenario.Request(Fixture(), Path.Combine(scenario.Root, "missing.git")), settings, clock, CancellationToken.None);
		var savedFailure = settings.BackupGitLastResult!;
		using (new FileStream(scenario.Clone + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
		{
			await GitMirrorRecorder.RunAsync(scenario.Mirror(), scenario.Request(Fixture()), settings, new FixedClock(Start.AddHours(1)), CancellationToken.None);
		}

		await Assert.That(ok.RecordError).IsNull();
		await Assert.That(saved.Succeeded).IsTrue();
		await Assert.That(saved.At).IsEqualTo(Start);
		await Assert.That(failed.Result.Outcome).IsEqualTo(GitMirrorOutcome.Failed);
		await Assert.That(savedFailure.Succeeded).IsFalse();
		await Assert.That(savedFailure.Message).IsEqualTo(failed.Result.Message);
		await Assert.That(settings.BackupGitLastResult!.At).IsEqualTo(Start);
	}

	private static readonly string[] GitHubHelperArguments = ["-c", "credential.helper=!gh auth git-credential"];

	private static bool HasHelper(ProcessRequest request) =>
		request.Arguments.Zip(request.Arguments.Skip(1)).Any(pair => pair.First == "-c" && pair.Second == GitHubHelperArguments[1]);

	private static ProcessResult? StopAtClone(ProcessRequest request, string? configuredHelper)
	{
		var command = ScriptedRunner.Command(request);
		if (command == "config")
		{
			return configuredHelper is null ? new ProcessResult(1, string.Empty, string.Empty) : new ProcessResult(0, configuredHelper + "\n", string.Empty);
		}

		return command == "clone" ? Failure("fatal: Authentication failed") : null;
	}

	[Test]
	[Arguments("https://github.com/me/logbook-backup.git", null, true)]
	[Arguments("https://GitHub.com/me/logbook-backup.git", null, true)]
	[Arguments("http://github.com/me/logbook-backup.git", null, true)]
	[Arguments("https://github.com/me/logbook-backup.git", "osxkeychain", false)]
	[Arguments("https://example.com/me/logbook-backup.git", null, false)]
	[Arguments("https://notgithub.com/me/logbook-backup.git", null, false)]
	[Arguments("git@github.com:me/logbook-backup.git", null, false)]
	[Arguments("ssh://git@github.com/me/logbook-backup.git", null, false)]
	public async Task A_github_https_URL_with_no_helper_gets_the_gh_helper_in_one_option_and_other_hosts_ssh_URLs_and_a_user_helper_do_not(string url, string? configuredHelper, bool expected)
	{
		using var scenario = new Scenario();
		var runner = new ScriptedRunner((request, _) => StopAtClone(request, configuredHelper));

		var result = await scenario.Mirror(runner).RunAsync(scenario.Request(Fixture(), url), CancellationToken.None);

		var clone = runner.Calls.Single(call => ScriptedRunner.Command(call) == "clone");
		await Assert.That(result.Outcome).IsEqualTo(GitMirrorOutcome.Failed);
		await Assert.That(HasHelper(clone)).IsEqualTo(expected);
		await Assert.That(clone.Arguments.Count(argument => argument.StartsWith("credential.helper=", StringComparison.Ordinal))).IsEqualTo(expected ? 1 : 0);
		// The check for a helper runs without the gh helper, and only for a github.com https URL.
		await Assert.That(runner.Calls.Where(call => ScriptedRunner.Command(call) == "config").All(call => !HasHelper(call))).IsTrue();
		await Assert.That(runner.Calls.Any(call => ScriptedRunner.Command(call) == "config")).IsEqualTo(url.StartsWith("http", StringComparison.Ordinal) && new Uri(url).Host.Equals("github.com", StringComparison.OrdinalIgnoreCase));
	}

	[Test]
	public async Task The_gh_helper_reaches_every_git_call_of_the_run()
	{
		using var scenario = new Scenario();
		var runner = new ScriptedRunner((request, _) => ScriptedRunner.Command(request) switch
		{
			"config" when request.Arguments.Contains("--get-urlmatch") => new ProcessResult(1, string.Empty, string.Empty),
			"config" => new ProcessResult(0, "https://github.com/me/logbook-backup.git\n", string.Empty),
			"fetch" => Failure("fatal: Authentication failed"),
			_ => null,
		});
		Git(scenario.Root, "clone", "--quiet", scenario.Bare, scenario.Clone);

		await scenario.Mirror(runner).RunAsync(scenario.Request(Fixture(), "https://github.com/me/logbook-backup.git"), CancellationToken.None);

		var fetch = runner.Calls.Single(call => ScriptedRunner.Command(call) == "fetch");
		await Assert.That(HasHelper(fetch)).IsTrue();
	}

	[Test]
	public async Task A_push_call_carries_exactly_one_gh_helper_option()
	{
		using var scenario = new Scenario();
		var url = "https://github.com/me/logbook-backup.git";
		var runner = new ScriptedRunner((request, _) => ScriptedRunner.Command(request) switch
		{
			"config" when request.Arguments.Contains("--get-urlmatch") => new ProcessResult(1, string.Empty, string.Empty),
			"config" => new ProcessResult(0, url + "\n", string.Empty),
			"push" => Failure("fatal: Authentication failed"),
			"fetch" => new ProcessResult(0, string.Empty, string.Empty),
			_ => null,
		});
		Git(scenario.Root, "clone", "--quiet", scenario.Bare, scenario.Clone);

		var result = await scenario.Mirror(runner).RunAsync(scenario.Request(Fixture(), url), CancellationToken.None);

		var push = runner.Calls.Single(call => ScriptedRunner.Command(call) == "push");
		await Assert.That(result.Outcome).IsEqualTo(GitMirrorOutcome.Failed);
		await Assert.That(push.Arguments.Count(argument => argument.StartsWith("credential.helper=", StringComparison.Ordinal))).IsEqualTo(1);
		await Assert.That(HasHelper(push)).IsTrue();
	}

	[Test]
	public async Task A_missing_git_gives_a_clear_failed_result_with_no_retry_and_no_exception_and_status_keeps_it()
	{
		using var scenario = new Scenario();
		var folder = ShipyardLogbookFolder.Resolve(name => name == ShipyardLogbookFolder.HomeVariable ? Path.Combine(scenario.Root, "home") : null, scenario.Root);
		folder.EnsureExists();
		var settings = new UserSettings(folder);
		var url = "https://github.com/me/logbook-backup.git";
		var runner = new ScriptedRunner((_, _) => throw new ProcessStartException($"Could not run git: No such file or directory ({url})"));

		var run = await GitMirrorRecorder.RunAsync(scenario.Mirror(runner), scenario.Request(Fixture(), url), settings, new FixedClock(Start), CancellationToken.None);

		await Assert.That(run.Result.Outcome).IsEqualTo(GitMirrorOutcome.Failed);
		await Assert.That(run.Result.Message).Contains("Git could not be started").And.Contains("Install git").And.Contains("PATH");
		await Assert.That(run.Result.Message).DoesNotContain(url);
		await Assert.That(run.Result.Attempts).IsEqualTo(1);
		await Assert.That(scenario.Delays).IsEmpty();
		await Assert.That(settings.BackupGitLastResult!.Succeeded).IsFalse();
		await Assert.That(settings.BackupGitLastResult!.Message).Contains("Git could not be started");
	}

	/// <summary>Starts every process with a temporary folder first on the PATH. The folder holds a fake git and a fake gh.</summary>
	private sealed class FakeToolsRunner(string bin, string log) : IProcessRunner
	{
		private readonly ProcessRunner _real = new();

		public List<ProcessRequest> Calls { get; } = [];

		public Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken)
		{
			Calls.Add(request);
			var environment = new Dictionary<string, string?>(request.Environment ?? new Dictionary<string, string?>())
			{
				["PATH"] = bin + Path.PathSeparator + "/usr/bin" + Path.PathSeparator + "/bin",
				["FAKE_LOG"] = log,
			};
			// A process start looks up the command in the PATH of this process, not in the PATH of the child. So the fake git is started by its full path.
			var command = request.Command == "git" ? Path.Combine(bin, "git") : request.Command;
			return _real.RunAsync(request with { Command = command, Environment = Isolated(environment) }, cancellationToken);
		}
	}

	[Test]
	public async Task The_isolated_git_environment_calls_no_credential_helper_of_the_user_and_reads_no_user_config()
	{
		using var scenario = new Scenario();
		var marker = Path.Combine(scenario.Root, "helper-was-called");
		File.WriteAllText(Path.Combine(IsolatedHome, ".gitconfig"), $"[credential]\n\thelper = !touch {marker}\n[user]\n\tname = Real User\n");
		var runner = new IsolatedRunner();

		var helpers = await runner.RunAsync(new ProcessRequest("git", ["config", "--get-all", "credential.helper"], scenario.Root), CancellationToken.None);
		var name = await runner.RunAsync(new ProcessRequest("git", ["config", "--get", "user.name"], scenario.Root), CancellationToken.None);
		var origin = await runner.RunAsync(new ProcessRequest("git", ["ls-remote", scenario.Bare], scenario.Root), CancellationToken.None);
		File.Delete(Path.Combine(IsolatedHome, ".gitconfig"));

		await Assert.That(helpers.Output.Trim()).IsEmpty();
		await Assert.That(name.ExitCode).IsNotEqualTo(0);
		await Assert.That(origin.ExitCode).IsEqualTo(0);
		await Assert.That(File.Exists(marker)).IsFalse();
	}

	[Test]
	public async Task The_token_of_the_gh_helper_goes_from_gh_to_git_only_and_never_to_arguments_the_environment_a_file_a_log_or_the_result()
	{
		if (OperatingSystem.IsWindows())
		{
			return;
		}

		using var scenario = new Scenario();
		var bin = Directory.CreateDirectory(Path.Combine(scenario.Root, "bin")).FullName;
		var log = Path.Combine(scenario.Root, "fake.log");
		File.WriteAllText(Path.Combine(bin, "token"), Token);
		await WriteScript(Path.Combine(bin, "gh"), """
			#!/bin/sh
			echo "gh $*" >> "$FAKE_LOG"
			if [ "$1 $2 $3" = "auth git-credential get" ]; then
			  cat > /dev/null
			  printf 'username=x-access-token\npassword=%s\n' "$(cat "$(dirname "$0")/token")"
			fi
			""");
		await WriteScript(Path.Combine(bin, "git"), """
			#!/bin/sh
			echo "git $*" >> "$FAKE_LOG"
			case " $* " in *" config --get-urlmatch "*) exit 1;; esac
			for a in "$@"; do case "$a" in credential.helper=!*) helper="${a#credential.helper=!}";; esac; done
			if [ -n "$helper" ]; then
			  cred=$(printf 'protocol=https\nhost=github.com\n\n' | sh -c "$helper get")
			  case "$cred" in *password=*) echo "helper gave a password" >> "$FAKE_LOG";; esac
			fi
			echo "fatal: Authentication failed for 'https://github.com/me/logbook-backup.git/'" >&2
			exit 128
			""");
		var runner = new FakeToolsRunner(bin, log);

		var result = await scenario.Mirror(runner).RunAsync(scenario.Request(Fixture(), "https://github.com/me/logbook-backup.git"), CancellationToken.None);

		var logText = File.ReadAllText(log);
		await Assert.That(result.Outcome).IsEqualTo(GitMirrorOutcome.Failed);
		await Assert.That(logText).Contains("gh auth git-credential get").And.Contains("helper gave a password");
		await Assert.That(logText).Contains("credential.helper=!gh auth git-credential");
		foreach (var text in new[] { logText, result.Message, result.ToString() })
		{
			await Assert.That(text).DoesNotContain(Token);
		}

		await Assert.That(runner.Calls.SelectMany(call => call.Arguments).Concat(runner.Calls.SelectMany(call => (call.Environment ?? new Dictionary<string, string?>()).Values)).Any(value => value?.Contains(Token, StringComparison.Ordinal) == true)).IsFalse();
		foreach (var file in Directory.EnumerateFiles(scenario.Root, "*", SearchOption.AllDirectories).Where(file => Path.GetFileName(file) != "token"))
		{
			await Assert.That(File.ReadAllText(file)).DoesNotContain(Token);
		}
	}

	private static string Content(TenantArchiveContent tenant) => System.Text.Json.JsonSerializer.Serialize(tenant, AgentLogbook.Core.Rpc.RpcWire.JsonOptions);

	private static TenantArchiveContent TenantOf(string folder) => ProjectArchive.ReadTenantFolder(Path.Combine(folder, TenantId, "tenant"));

	/// <summary>A fresh clone of the remote at one commit: what a user does to restore.</summary>
	private static string Checkout(Scenario scenario, string commit)
	{
		var folder = Path.Combine(scenario.Root, "restore-" + commit[..8]);
		Git(scenario.Root, "clone", "--quiet", scenario.Bare, folder);
		Git(folder, "checkout", "--quiet", commit);
		return folder;
	}

	[Test]
	public async Task The_tenant_data_is_in_the_mirror_and_every_commit_gives_back_the_tenant_data_of_its_time()
	{
		using var scenario = new Scenario();
		var bundle = Fixture();
		var first = await scenario.Mirror().RunAsync(scenario.Request(bundle, tenant: _ => Task.FromResult<TenantArchiveContent?>(TenantFixture.Clean("Night"))), CancellationToken.None);
		var firstCommit = scenario.Remote(scenario.Bare, "rev-parse", "main").Trim();
		var same = await scenario.Mirror().RunAsync(scenario.Request(bundle, tenant: _ => Task.FromResult<TenantArchiveContent?>(TenantFixture.Clean("Night"))), CancellationToken.None);
		var second = await scenario.Mirror().RunAsync(scenario.Request(bundle, tenant: _ => Task.FromResult<TenantArchiveContent?>(TenantFixture.Clean("Day"))), CancellationToken.None);
		var secondCommit = scenario.Remote(scenario.Bare, "rev-parse", "main").Trim();

		await Assert.That(first.Outcome).IsEqualTo(GitMirrorOutcome.Pushed);
		await Assert.That(same.Outcome).IsEqualTo(GitMirrorOutcome.NoChange);
		await Assert.That(second.Outcome).IsEqualTo(GitMirrorOutcome.Pushed);
		await Assert.That(scenario.Commits()).IsEqualTo(2);
		var files = scenario.Files();
		await Assert.That(files).Contains($"{TenantId}/tenant/tenant.json");
		await Assert.That(files.Count(file => file.StartsWith($"{TenantId}/tenant/canvasScripts/", StringComparison.Ordinal) && file.EndsWith("--waves.ts", StringComparison.Ordinal))).IsEqualTo(1);
		await Assert.That(files.Count(file => file.StartsWith($"{TenantId}/tenant/backgrounds/", StringComparison.Ordinal) && file.EndsWith("--sky.png", StringComparison.Ordinal))).IsEqualTo(1);
		await Assert.That(files.Any(file => file.StartsWith($"{TenantId}/projects/", StringComparison.Ordinal))).IsTrue();
		// A restore from the older commit gives the older data, and the newer commit gives the newer data. The image is the same bytes.
		var older = TenantOf(Checkout(scenario, firstCommit));
		var newer = TenantOf(Checkout(scenario, secondCommit));
		await Assert.That(Content(older)).IsEqualTo(Content(TenantFixture.Clean("Night")));
		await Assert.That(Content(newer)).IsEqualTo(Content(TenantFixture.Clean("Day")));
		await Assert.That(older.BackgroundImages.Single().Data).IsEquivalentTo(TenantFixture.ImageBytes);
	}

	[Test]
	public async Task A_secret_in_the_tenant_data_reaches_no_file_no_file_name_no_commit_and_no_message_and_a_second_run_changes_nothing()
	{
		using var scenario = new Scenario();
		var bundle = Fixture();
		var request = scenario.Request(bundle, tenant: _ => Task.FromResult<TenantArchiveContent?>(TenantFixture.WithSecrets()));

		var result = await scenario.Mirror().RunAsync(request, CancellationToken.None);
		var again = await scenario.Mirror().RunAsync(request, CancellationToken.None);

		await Assert.That(result.Outcome).IsEqualTo(GitMirrorOutcome.Pushed).Because(result.Message);
		await Assert.That(again.Outcome).IsEqualTo(GitMirrorOutcome.NoChange);
		await Assert.That(scenario.Commits()).IsEqualTo(1);
		// Everything git holds: all file names, all file text, the commit messages, and the whole patch history.
		var everything = string.Join(
			'\n',
			scenario.Files().Concat(scenario.Files().Where(file => !file.EndsWith(".png", StringComparison.Ordinal)).Select(file => scenario.Remote(scenario.Bare, "show", $"main:{file}"))).Append(scenario.Remote(scenario.Bare, "log", "-p", "--all", "--format=fuller")));
		foreach (var secret in new[] { TenantFixture.Secret, TenantFixture.OlderSecret })
		{
			await Assert.That(everything.Contains(secret[4..], StringComparison.Ordinal)).IsFalse();
			await Assert.That(result.Message.Contains(secret[4..], StringComparison.Ordinal)).IsFalse();
			await Assert.That(result.Redactions.Any(finding => finding.FileName.Contains(secret[4..], StringComparison.Ordinal))).IsFalse();
			foreach (var file in Directory.EnumerateFiles(scenario.Clone, "*", SearchOption.AllDirectories).Where(file => !file.Contains(Path.DirectorySeparatorChar + ".git" + Path.DirectorySeparatorChar, StringComparison.Ordinal)))
			{
				await Assert.That(file.Contains(secret[4..], StringComparison.Ordinal)).IsFalse();
			}
		}

		await Assert.That(everything).Contains("[REDACTED:github-token]");
		await Assert.That(result.Redactions.Any(finding => finding.FileName.StartsWith("theme ", StringComparison.Ordinal))).IsTrue();
		// The restore reads the mirror folder as a valid section, and it keeps the placeholders.
		var restored = TenantOf(Checkout(scenario, scenario.Remote(scenario.Bare, "rev-parse", "main").Trim()));
		await Assert.That(restored.Contexts.Single().Head.Title).IsEqualTo("Shared [REDACTED:github-token]");
	}

	[Test]
	public async Task The_project_folders_are_the_same_bytes_with_or_without_tenant_data_and_a_version_3_archive_is_unchanged()
	{
		using var without = new Scenario();
		using var with = new Scenario();
		var bundle = Fixture();
		await without.Mirror().RunAsync(without.Request(bundle), CancellationToken.None);
		await with.Mirror().RunAsync(with.Request(bundle, tenant: _ => Task.FromResult<TenantArchiveContent?>(TenantFixture.Clean())), CancellationToken.None);

		var projects = without.Files();
		await Assert.That(projects.All(file => file.StartsWith($"{TenantId}/projects/", StringComparison.Ordinal) || file == ".gitattributes")).IsTrue();
		await Assert.That(with.Files().Where(file => !file.StartsWith($"{TenantId}/tenant/", StringComparison.Ordinal))).IsEquivalentTo(projects);
		foreach (var file in projects)
		{
			await Assert.That(with.Remote(with.Bare, "show", $"main:{file}")).IsEqualTo(without.Remote(without.Bare, "show", $"main:{file}"));
		}

		// The normal export (version 3) writes the bytes of the stored version 3 fixture, apart from the time of the export.
		var source = ProjectArchive.Read(ProjectArchiveFixture.Unpack());
		var output = Path.Combine(Directory.CreateTempSubdirectory("logbook-v3-bytes-").FullName, "written");
		ProjectArchive.Write(source.Bundle, source.Manifest.ProjectId, output, Path.GetTempPath(), includeInstructions: false, force: false);
		var fixture = ProjectArchiveFixture.Unpack();
		var names = Directory.EnumerateFiles(fixture, "*", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(fixture, file)).Order(StringComparer.Ordinal).ToList();
		await Assert.That(Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(output, file)).Order(StringComparer.Ordinal)).IsEquivalentTo(names);
		foreach (var name in names.Where(name => name != "manifest.json"))
		{
			await Assert.That(File.ReadAllBytes(Path.Combine(output, name))).IsEquivalentTo(File.ReadAllBytes(Path.Combine(fixture, name)));
		}

		var written = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(output, "manifest.json")))!.AsObject();
		var stored = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(fixture, "manifest.json")))!.AsObject();
		await Assert.That(written["version"]!.GetValue<int>()).IsEqualTo(3);
		written.Remove("generatedAt");
		stored.Remove("generatedAt");
		await Assert.That(written.ToJsonString()).IsEqualTo(stored.ToJsonString());
		await Assert.That(written.ContainsKey("tenant")).IsFalse();
	}

	// --- A project that cannot be exported does not stop the others (ISS_21W06V4V758DZ9AZ0Y6S1YJXVP) ---

	/// <summary>Three projects. A change in the relations of the first project gives a new commit that touches only that project.</summary>
	private static (MigrationBundle Good, IReadOnlyList<string> Ids) ThreeProjects()
	{
		var good = TenantMirrorTests.Merge(TenantMirrorTests.Tenant(), TenantMirrorTests.Copy(TenantMirrorTests.Fixture(), "c1"), reverse: false);
		return (good, TenantMirrorTests.ProjectIdsOf(good));
	}

	private static MigrationBundle ChangeFirstProject(MigrationBundle bundle, string projectId)
	{
		var ids = bundle.Chains.Entities.Where(chain => chain.Head.ProjectId == projectId).Select(chain => chain.Head.Id).ToHashSet();
		return bundle with { Relations = [.. bundle.Relations.Select(relation => ids.Contains(relation.FromId) && relation.Type == "tracks" ? relation with { CreatedAt = "2027-01-01T00:00:00.000Z" } : relation)] };
	}

	[Test]
	public async Task A_broken_project_fails_alone_the_good_projects_are_pushed_byte_for_byte_as_without_it_and_its_old_folder_stays()
	{
		using var scenario = new Scenario();
		using var reference = new Scenario();
		var (good, ids) = ThreeProjects();
		var changed = ChangeFirstProject(good, ids[0]);
		var broken = TenantMirrorTests.WithBrokenChain(changed, ids[1], out var record);
		var first = await scenario.Mirror().RunAsync(Many(scenario, Tenant("default", good)), CancellationToken.None);
		var oldFolder = scenario.Remote(scenario.Bare, "rev-parse", $"main:{TenantId}/projects/{ids[1]}").Trim();

		var result = await scenario.Mirror().RunAsync(Many(scenario, Tenant("default", broken)), CancellationToken.None);
		await reference.Mirror().RunAsync(Many(reference, Tenant("default", good)), CancellationToken.None);
		await reference.Mirror().RunAsync(Many(reference, Tenant("default", changed)), CancellationToken.None);

		await Assert.That(first.Outcome).IsEqualTo(GitMirrorOutcome.Pushed);
		await Assert.That(result.Outcome).IsEqualTo(GitMirrorOutcome.PartialFailure);
		await Assert.That(result.Succeeded).IsFalse();
		await Assert.That(result.ProjectFailures.Select(failure => failure.ProjectId)).IsEquivalentTo([ids[1]]);
		await Assert.That(result.TenantFailures).IsEmpty();
		await Assert.That(result.Message).Contains("1 of 3 projects could not be exported").And.Contains($"Project {ids[1]} cannot be mirrored: ").And.Contains($"Record: {record} (issue)");
		// The good projects are committed and pushed; the commit touches only the first project.
		await Assert.That(scenario.Commits()).IsEqualTo(2);
		var touched = scenario.Remote(scenario.Bare, "diff", "--name-only", "main~1", "main").Split('\n', StringSplitOptions.RemoveEmptyEntries);
		await Assert.That(touched).IsNotEmpty();
		await Assert.That(touched.All(file => file.StartsWith($"{TenantId}/projects/{ids[0]}/", StringComparison.Ordinal))).IsTrue();
		// The folder of the broken project is the one of the last commit, and no other folder was touched by an undo.
		await Assert.That(scenario.Remote(scenario.Bare, "rev-parse", $"main:{TenantId}/projects/{ids[1]}").Trim()).IsEqualTo(oldFolder);
		foreach (var id in new[] { ids[0], ids[2] })
		{
			await Assert.That(scenario.Remote(scenario.Bare, "rev-parse", $"main:{TenantId}/projects/{id}").Trim())
				.IsEqualTo(reference.Remote(reference.Bare, "rev-parse", $"main:{TenantId}/projects/{id}").Trim());
		}

		await Assert.That(Git(scenario.Clone, "status", "--porcelain")).IsEqualTo(string.Empty);
	}

	[Test]
	public async Task A_content_hash_that_does_not_match_the_text_skips_that_project_and_names_the_record_and_the_good_projects_are_pushed()
	{
		using var scenario = new Scenario();
		var (good, ids) = ThreeProjects();
		var stale = TenantMirrorTests.WithStaleContentHash(good, ids[1], out var record);

		var result = await scenario.Mirror().RunAsync(Many(scenario, Tenant("default", stale)), CancellationToken.None);

		await Assert.That(result.Outcome).IsEqualTo(GitMirrorOutcome.PartialFailure).Because(result.Message);
		await Assert.That(result.ProjectFailures.Select(failure => failure.ProjectId)).IsEquivalentTo([ids[1]]);
		await Assert.That(result.Message).Contains($"Project {ids[1]} cannot be mirrored: ").And.Contains($"Archive content hash mismatch: {record}");
		var files = scenario.Files();
		await Assert.That(files).Contains($"{TenantId}/projects/{ids[0]}/manifest.json").And.Contains($"{TenantId}/projects/{ids[2]}/manifest.json");
		await Assert.That(files.Any(file => file.StartsWith($"{TenantId}/projects/{ids[1]}/", StringComparison.Ordinal))).IsFalse();
	}

	[Test]
	public async Task A_redaction_that_fails_for_one_project_gives_a_partial_failure_that_names_the_project_and_the_others_are_pushed()
	{
		using var scenario = new Scenario();
		var (good, ids) = ThreeProjects();
		var mirror = new GitMirror(new IsolatedRunner(), new FixedClock(Start), (_, _) => Task.CompletedTask)
		{
			RedactProject = project => project.Chains.Entities.Any(chain => chain.Head.Id == ids[2])
				? throw new SynchronizeException("The redaction refused a record. Record: ISS_TEST, revision 2.")
				: MirrorRedaction.Redact(project),
		};

		var result = await mirror.RunAsync(Many(scenario, Tenant("default", good)), CancellationToken.None);

		await Assert.That(result.Outcome).IsEqualTo(GitMirrorOutcome.PartialFailure).Because(result.Message);
		await Assert.That(result.ProjectFailures.Select(failure => failure.ProjectId)).IsEquivalentTo([ids[2]]);
		await Assert.That(result.Message).Contains($"Project {ids[2]} cannot be mirrored: The redaction refused a record.");
		await Assert.That(scenario.Files()).Contains($"{TenantId}/projects/{ids[0]}/manifest.json");
	}

	[Test]
	public async Task A_project_that_was_skipped_and_is_good_again_in_a_later_run_is_mirrored_and_the_result_names_no_skipped_project()
	{
		using var scenario = new Scenario();
		var (good, ids) = ThreeProjects();
		var broken = TenantMirrorTests.WithBrokenChain(good, ids[1], out _);

		var first = await scenario.Mirror().RunAsync(Many(scenario, Tenant("default", broken)), CancellationToken.None);
		await Assert.That(first.Outcome).IsEqualTo(GitMirrorOutcome.PartialFailure);
		await Assert.That(scenario.Files().Any(file => file.StartsWith($"{TenantId}/projects/{ids[1]}/", StringComparison.Ordinal))).IsFalse();

		var second = await scenario.Mirror().RunAsync(Many(scenario, Tenant("default", good)), CancellationToken.None);

		await Assert.That(second.Outcome).IsEqualTo(GitMirrorOutcome.Pushed).Because(second.Message);
		await Assert.That(second.ProjectFailures).IsEmpty();
		await Assert.That(second.Message).DoesNotContain(ids[1]);
		await Assert.That(scenario.Files()).Contains($"{TenantId}/projects/{ids[1]}/manifest.json");
	}

	[Test]
	public async Task When_every_project_of_the_only_tenant_is_broken_git_does_not_start_and_the_result_is_failed_and_names_each_project()
	{
		using var scenario = new Scenario();
		var (good, ids) = ThreeProjects();
		var broken = ids.Aggregate(good, (bundle, id) => TenantMirrorTests.WithBrokenChain(bundle, id, out _));
		var runner = new ScriptedRunner();

		var result = await scenario.Mirror(runner).RunAsync(Many(scenario, Tenant("default", broken)), CancellationToken.None);

		await Assert.That(result.Outcome).IsEqualTo(GitMirrorOutcome.Failed);
		await Assert.That(result.ProjectFailures.Select(failure => failure.ProjectId)).IsEquivalentTo(ids);
		foreach (var id in ids)
		{
			await Assert.That(result.Message).Contains($"Project {id} cannot be mirrored: ");
		}

		await Assert.That(runner.Calls.Count).IsEqualTo(0);
	}

	[Test]
	public async Task A_tenant_whose_projects_are_all_broken_fails_alone_and_a_good_tenant_with_a_broken_project_is_reported_with_its_tenant_name()
	{
		using var scenario = new Scenario();
		var (good, ids) = ThreeProjects();
		var allBroken = ids.Aggregate(good, (bundle, id) => TenantMirrorTests.WithBrokenChain(bundle, id, out _));
		var oneBroken = TenantMirrorTests.WithBrokenChain(good, ids[2], out _);

		var result = await scenario.Mirror().RunAsync(Many(scenario, Tenant("default", oneBroken), Tenant("work", allBroken)), CancellationToken.None);

		await Assert.That(result.Outcome).IsEqualTo(GitMirrorOutcome.PartialFailure);
		await Assert.That(result.TenantFailures.Select(failure => failure.Label)).IsEquivalentTo(["work"]);
		await Assert.That(result.ProjectFailures.Where(failure => failure.TenantLabel == "default").Select(failure => failure.ProjectId)).IsEquivalentTo([ids[2]]);
		await Assert.That(result.Message).Contains("Tenant work:").And.Contains("Tenant default: Project ").And.Contains("1 of 2 tenants failed").And.Contains("1 of 3 projects could not be exported");
		var files = scenario.Files();
		await Assert.That(files).Contains($"{TenantId}/projects/{ids[0]}/manifest.json");
		await Assert.That(files.Any(file => file.StartsWith($"{TenantId}/projects/{ids[2]}/", StringComparison.Ordinal))).IsFalse();
		await Assert.That(files.Any(file => file.StartsWith($"{TenantId}.work/", StringComparison.Ordinal))).IsFalse();
	}

	[Test]
	public async Task A_tenant_level_context_with_a_patch_that_cannot_be_applied_fails_that_tenant_alone_with_no_uncaught_exception()
	{
		using var scenario = new Scenario();
		var bundle = Fixture();
		var id = ProjectId(bundle);
		var broken = MirrorRedactionTests.WithBrokenContextPatch(TenantFixture.WithSecrets());

		var result = await scenario.Mirror().RunAsync(Many(scenario, Tenant("default", bundle, TenantFixture.Clean()), Tenant("work", bundle, broken)), CancellationToken.None);

		await Assert.That(result.Outcome).IsEqualTo(GitMirrorOutcome.PartialFailure).Because(result.Message);
		await Assert.That(result.TenantFailures.Select(failure => failure.Label)).IsEquivalentTo(["work"]);
		await Assert.That(result.Message).Contains("Record: CTX_SHARED, revision 2");
		var files = scenario.Files();
		await Assert.That(files).Contains($"{TenantId}/projects/{id}/manifest.json");
		await Assert.That(files.Any(file => file.StartsWith($"{TenantId}.work/", StringComparison.Ordinal))).IsFalse();
	}

	// --- Every tenant in one clone (ISS_2ZT5FV1H689AZS5QX60NWG12G3) ---

	private static MirrorTenant Tenant(string name, MigrationBundle bundle, TenantArchiveContent? content = null) =>
		new(name, TenantMirror.FolderFor(TenantId, name), _ => Task.FromResult(bundle), content is null ? null : _ => Task.FromResult<TenantArchiveContent?>(content));

	private static MirrorTenant Failing(string name, string message) =>
		new(name, TenantMirror.FolderFor(TenantId, name), _ => throw new InvalidOperationException(message));

	private static GitMirrorRequest Many(Scenario scenario, params MirrorTenant[] tenants) => new(scenario.Bare, scenario.Clone, tenants);

	private static string Tree(Scenario scenario, string? bare = null) => scenario.Remote(bare ?? scenario.Bare, "rev-parse", "main^{tree}").Trim();

	[Test]
	public async Task Two_tenants_with_the_same_project_id_do_not_clash_one_commit_holds_both_and_the_default_folder_is_the_single_tenant_folder()
	{
		using var scenario = new Scenario();
		var bundle = Fixture();
		var id = ProjectId(bundle);

		var many = await scenario.Mirror().RunAsync(Many(scenario, Tenant("default", bundle, TenantFixture.Clean("Night")), Tenant("work", bundle, TenantFixture.Clean("Night"))), CancellationToken.None);
		var files = scenario.Files();

		await Assert.That(many.Outcome).IsEqualTo(GitMirrorOutcome.Pushed).Because(many.Message);
		await Assert.That(scenario.Commits()).IsEqualTo(1);
		await Assert.That(files).Contains($"{TenantId}/projects/{id}/manifest.json");
		await Assert.That(files).Contains($"{TenantId}.work/projects/{id}/manifest.json");
		await Assert.That(files).Contains($"{TenantId}/tenant/tenant.json");
		await Assert.That(files).Contains($"{TenantId}.work/tenant/tenant.json");
		await Assert.That(files.All(file => file == ".gitattributes" || file.StartsWith($"{TenantId}/", StringComparison.Ordinal) || file.StartsWith($"{TenantId}.work/", StringComparison.Ordinal))).IsTrue();
		await Assert.That(many.Message).Contains("2 tenants");

		// The default folder holds the same bytes as a run with one tenant (the output that existed before more tenants).
		using var single = new Scenario();
		await single.Mirror().RunAsync(single.Request(bundle, tenant: _ => Task.FromResult<TenantArchiveContent?>(TenantFixture.Clean("Night"))), CancellationToken.None);
		foreach (var file in single.Files().Where(file => file != ".gitattributes"))
		{
			await Assert.That(scenario.Remote(scenario.Bare, "show", $"main:{file}")).IsEqualTo(single.Remote(single.Bare, "show", $"main:{file}"));
		}

		await Assert.That(files.Count(file => file.StartsWith($"{TenantId}/", StringComparison.Ordinal))).IsEqualTo(single.Files().Count(file => file.StartsWith($"{TenantId}/", StringComparison.Ordinal)));
	}

	[Test]
	public async Task A_change_in_one_tenant_changes_only_its_folder_and_the_same_data_gives_the_same_tree_in_any_order_and_no_commit()
	{
		using var scenario = new Scenario();
		var bundle = Fixture();
		var changed = WithOverride(bundle, "# changed\n");

		await scenario.Mirror().RunAsync(Many(scenario, Tenant("default", bundle), Tenant("work", bundle)), CancellationToken.None);
		var same = await scenario.Mirror().RunAsync(Many(scenario, Tenant("work", bundle), Tenant("default", bundle)), CancellationToken.None);
		var after = await scenario.Mirror().RunAsync(Many(scenario, Tenant("default", bundle), Tenant("work", changed)), CancellationToken.None);

		await Assert.That(same.Outcome).IsEqualTo(GitMirrorOutcome.NoChange);
		await Assert.That(after.Outcome).IsEqualTo(GitMirrorOutcome.Pushed);
		await Assert.That(scenario.Commits()).IsEqualTo(2);
		var touched = scenario.Remote(scenario.Bare, "diff", "--name-only", "main~1", "main").Split('\n', StringSplitOptions.RemoveEmptyEntries);
		await Assert.That(touched).IsNotEmpty();
		await Assert.That(touched.All(file => file.StartsWith($"{TenantId}.work/", StringComparison.Ordinal))).IsTrue();

		// The order of the list does not change the tree.
		using var other = new Scenario();
		await other.Mirror().RunAsync(Many(other, Tenant("work", changed), Tenant("default", bundle)), CancellationToken.None);
		await Assert.That(Tree(other)).IsEqualTo(Tree(scenario));
	}

	[Test]
	public async Task A_tenant_that_fails_does_not_stop_the_others_the_result_is_a_partial_failure_without_the_secret_and_its_old_folder_stays()
	{
		using var scenario = new Scenario();
		var bundle = Fixture();
		var id = ProjectId(bundle);
		const string Secret = "Host=db.internal;Port=5432;Database=agent_logbook_work;Username=me;Password=hunter2hunter2;";

		var first = await scenario.Mirror().RunAsync(Many(scenario, Tenant("default", bundle), Failing("work", Secret)), CancellationToken.None);
		var filesAfterFirst = scenario.Files();
		var both = await scenario.Mirror().RunAsync(Many(scenario, Tenant("default", bundle), Tenant("work", bundle)), CancellationToken.None);
		var changed = WithOverride(bundle, "# changed\n");
		var third = await scenario.Mirror().RunAsync(Many(scenario, Tenant("default", changed), Failing("work", Secret)), CancellationToken.None);

		await Assert.That(first.Outcome).IsEqualTo(GitMirrorOutcome.PartialFailure);
		await Assert.That(first.Succeeded).IsFalse();
		await Assert.That(first.TenantFailures.Select(failure => failure.Label)).IsEquivalentTo(["work"]);
		await Assert.That(first.Message).Contains("Tenant work:").And.Contains("1 of 2 tenants");
		await Assert.That(first.Message + string.Join(' ', first.TenantFailures.Select(failure => failure.Message))).DoesNotContain("hunter2").And.DoesNotContain("db.internal").And.DoesNotContain("agent_logbook_work");
		await Assert.That(filesAfterFirst).Contains($"{TenantId}/projects/{id}/manifest.json");
		await Assert.That(filesAfterFirst.Any(file => file.StartsWith($"{TenantId}.work/", StringComparison.Ordinal))).IsFalse();
		await Assert.That(both.Outcome).IsEqualTo(GitMirrorOutcome.Pushed);
		// The failed tenant keeps the folder of the last commit, and the other tenant is still pushed.
		await Assert.That(third.Outcome).IsEqualTo(GitMirrorOutcome.PartialFailure);
		await Assert.That(scenario.Files()).Contains($"{TenantId}.work/projects/{id}/manifest.json");
		await Assert.That(scenario.Commits()).IsEqualTo(3);
		var touched = scenario.Remote(scenario.Bare, "diff", "--name-only", "main~1", "main").Split('\n', StringSplitOptions.RemoveEmptyEntries);
		await Assert.That(touched.All(file => file.StartsWith($"{TenantId}/", StringComparison.Ordinal))).IsTrue();
	}

	[Test]
	public async Task A_tenant_whose_files_cannot_be_written_is_undone_alone_and_the_others_are_pushed()
	{
		using var scenario = new Scenario();
		var bundle = Fixture();
		var id = ProjectId(bundle);
		var bad = TenantFixture.Clean("Night") with { BackgroundImages = [new ArchiveBackgroundImage(TenantFixture.ImageId, "x.bin", "image/x-unknown", TenantFixture.Stamp, TenantFixture.ImageBytes)] };

		await scenario.Mirror().RunAsync(Many(scenario, Tenant("default", bundle, TenantFixture.Clean("Night")), Tenant("work", bundle, TenantFixture.Clean("Night"))), CancellationToken.None);
		// The project of the work tenant is written first, then the tenant folder fails: the whole folder must go back to the last commit.
		var result = await scenario.Mirror().RunAsync(Many(scenario, Tenant("default", WithOverride(bundle, "# changed\n"), TenantFixture.Clean("Night")), Tenant("work", WithOverride(bundle, "# other\n"), bad)), CancellationToken.None);

		await Assert.That(result.Outcome).IsEqualTo(GitMirrorOutcome.PartialFailure);
		await Assert.That(result.TenantFailures.Single().Label).IsEqualTo("work");
		await Assert.That(result.TenantFailures.Single().Message).Contains("could not be written");
		var touched = scenario.Remote(scenario.Bare, "diff", "--name-only", "main~1", "main").Split('\n', StringSplitOptions.RemoveEmptyEntries);
		await Assert.That(touched).IsNotEmpty();
		await Assert.That(touched.All(file => file.StartsWith($"{TenantId}/", StringComparison.Ordinal))).IsTrue();
		await Assert.That(scenario.Files()).Contains($"{TenantId}.work/projects/{id}/manifest.json");
		await Assert.That(Git(scenario.Clone, "status", "--porcelain")).IsEqualTo(string.Empty);
	}

	[Test]
	public async Task When_every_tenant_fails_nothing_starts_git_and_the_result_names_each_tenant_and_a_single_failed_tenant_keeps_its_plain_message()
	{
		using var scenario = new Scenario();
		var runner = new ScriptedRunner();

		var all = await scenario.Mirror(runner).RunAsync(Many(scenario, Failing("default", "boom one"), Failing("work", "boom two")), CancellationToken.None);
		var one = await scenario.Mirror(runner).RunAsync(Many(scenario, Failing("default", "boom one")), CancellationToken.None);
		var none = await scenario.Mirror(runner).RunAsync(Many(scenario), CancellationToken.None);

		await Assert.That(all.Outcome).IsEqualTo(GitMirrorOutcome.Failed);
		await Assert.That(all.Message).Contains("all 2 tenants").And.Contains("Tenant default:").And.Contains("boom two");
		await Assert.That(one.Message).IsEqualTo("The data to mirror could not be read: boom one");
		await Assert.That(none.Outcome).IsEqualTo(GitMirrorOutcome.Failed);
		await Assert.That(runner.Calls.Count).IsEqualTo(0);
	}

	[Test]
	public async Task Two_tenants_that_share_a_folder_name_fail_the_second_one_and_a_tenant_that_is_left_out_of_the_list_keeps_its_folder_and_a_new_tenant_is_added()
	{
		using var scenario = new Scenario();
		var bundle = Fixture();
		var id = ProjectId(bundle);

		var clash = await scenario.Mirror().RunAsync(Many(scenario, Tenant("default", bundle), new MirrorTenant("again", TenantId, _ => Task.FromResult(bundle))), CancellationToken.None);
		await scenario.Mirror().RunAsync(Many(scenario, Tenant("default", bundle), Tenant("work", bundle)), CancellationToken.None);
		var removed = await scenario.Mirror().RunAsync(Many(scenario, Tenant("default", bundle)), CancellationToken.None);
		var added = await scenario.Mirror().RunAsync(Many(scenario, Tenant("default", bundle), Tenant("play", bundle)), CancellationToken.None);

		await Assert.That(clash.Outcome).IsEqualTo(GitMirrorOutcome.PartialFailure);
		await Assert.That(clash.Message).Contains("Tenant again:").And.Contains("same name");
		await Assert.That(removed.Outcome).IsEqualTo(GitMirrorOutcome.NoChange);
		await Assert.That(added.Outcome).IsEqualTo(GitMirrorOutcome.Pushed);
		var files = scenario.Files();
		await Assert.That(files).Contains($"{TenantId}.work/projects/{id}/manifest.json");
		await Assert.That(files).Contains($"{TenantId}.play/projects/{id}/manifest.json");
	}

	[Test]
	public async Task The_folder_of_a_tenant_is_the_login_for_default_and_the_login_and_the_name_for_another_tenant()
	{
		await Assert.That(TenantMirror.FolderFor("local-alice", "default")).IsEqualTo("local-alice");
		await Assert.That(TenantMirror.FolderFor("local-alice", "work")).IsEqualTo("local-alice.work");
	}

	private static async Task WriteScript(string path, string body)
	{
		await File.WriteAllTextAsync(path, body.Replace("\r\n", "\n") + "\n");
		if (!OperatingSystem.IsWindows())
		{
			File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		}
	}
}
