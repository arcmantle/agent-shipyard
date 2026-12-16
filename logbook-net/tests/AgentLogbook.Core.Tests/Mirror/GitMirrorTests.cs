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

	/// <summary>Runs the real git, except for the steps that a test changes.</summary>
	private sealed class ScriptedRunner(Func<ProcessRequest, int, ProcessResult?>? intercept = null, Action<ProcessRequest>? before = null) : IProcessRunner
	{
		private readonly ProcessRunner _real = new();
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

		public GitMirror Mirror(IProcessRunner? runner = null) => new(runner ?? new ProcessRunner(), new FixedClock(Start), (time, _) =>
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
		var result = new ProcessRunner().RunAsync(new ProcessRequest("git", args, directory, new Dictionary<string, string?> { ["GIT_TERMINAL_PROMPT"] = "0" }), CancellationToken.None).GetAwaiter().GetResult();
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
		var overrideFile = scenario.Files().Single(file => file.Contains("/instructions/", StringComparison.Ordinal) && file.EndsWith(".md", StringComparison.Ordinal) && !file.Contains("/history/", StringComparison.Ordinal));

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
	public async Task A_run_where_redaction_breaks_a_JSON_file_commits_nothing_and_names_the_file_only()
	{
		using var scenario = new Scenario();
		// A JSON text inside a JSON file: the unquoted-value rule eats the backslash that escapes the closing quote.
		var script = new ArchiveCanvasScript("9d1f3c1e-0000-4000-8000-000000000001", "Script", "script", "{\"note\":\"token=abcdefgh12345678\"}", "export default 1;\n", false, "2026-01-01T00:00:00.000Z", "2026-01-01T00:00:00.000Z");
		var tenant = new TenantArchiveContent([], [script], [], [], [], []);

		var result = await scenario.Mirror().RunAsync(scenario.Request(Fixture(), tenant: _ => Task.FromResult<TenantArchiveContent?>(tenant)), CancellationToken.None);

		await Assert.That(result.Outcome).IsEqualTo(GitMirrorOutcome.Failed);
		await Assert.That(result.Message).Contains("Redaction broke the JSON").And.Contains("tenant.json").And.DoesNotContain("abcdefgh12345678");
		await Assert.That(result.Attempts).IsEqualTo(1);
		await Assert.That(scenario.Remote(scenario.Bare, "branch", "--list").Trim()).IsEqualTo(string.Empty);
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

	// An issue (or other entity) with one revision gets a new title. The hash and the baseline delta follow, so the bundle stays valid.
	private static MigrationBundle WithSecretTitle(MigrationBundle bundle)
	{
		var chain = bundle.Chains.Entities.First(item => item.Head.Kind == "issue" && item.Deltas.Count == 1);
		var head = chain.Head with { Title = $"Rotate {TitleSecret} and {TitleSecretTwo} now" };
		head = head with { ContentHash = ProjectBundle.HeadHash(head) };
		var patch = ReverseFieldPatch.Create(ProjectBundle.EntityState(head), ProjectBundle.EntityState(head), ReversePatchRegistry.For(RevisionPatchRecordKind.Entity));
		var delta = chain.Deltas[0] with { PatchFormat = patch.PatchFormat, ReversePatch = patch.ReversePatch, SourceHash = patch.SourceHash, TargetHash = patch.TargetHash };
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
		var first = chain.Deltas[0] with { PatchFormat = baseline.PatchFormat, ReversePatch = baseline.ReversePatch, SourceHash = baseline.SourceHash, TargetHash = baseline.TargetHash };
		var second = first with { Id = "5b0f6f0e-6c52-4d1a-8a5b-0a0a0a0a0a0a", Revision = 2, PatchFormat = back.PatchFormat, ReversePatch = back.ReversePatch, SourceHash = back.SourceHash, TargetHash = back.TargetHash };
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
	public async Task A_mirror_folder_with_redactions_in_the_head_and_in_old_revisions_is_read_back_with_a_valid_hash_chain_and_a_second_run_gives_no_commit()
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
}
