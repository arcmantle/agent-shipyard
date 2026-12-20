using System.Text.Json;
using AgentLogbook.Cli.FakeHost;
using AgentLogbook.Core.Mirror;
using AgentLogbook.Core.Processes;
using AgentLogbook.Core.RevisionLedger;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.Synchronize;
using AgentLogbook.Storage;
using AgentLogbook.Testing;

namespace AgentLogbook.Cli.Tests.Serve;

/// <summary>
/// The restore of a project from a commit of the Git mirror: the mirror is written by <see cref="GitMirror"/> into a real temporary bare repository,
/// an older commit is checked out in a second clone, and the project folder of that commit is imported with the real <c>alog import</c> command.
/// </summary>
public class MirrorRestoreCommandTests
{
	[Before(Class)]
	public static void IsolateGit() => GitTestIsolation.Apply();

	private const string TenantId = "tenant-1";
	private const string Secret = "ghp_0123456789abcdefghijklmnopqrstuvwxyz";
	private const string SecondSecret = "ghp_zyxwvutsrqponmlkjihgfedcba9876543210";

	private static string Git(string directory, params string[] args)
	{
		var result = new ProcessRunner().RunAsync(new ProcessRequest("git", args, directory, new Dictionary<string, string?> { ["GIT_TERMINAL_PROMPT"] = "0" }), CancellationToken.None).GetAwaiter().GetResult();
		return result.ExitCode == 0 ? result.Output : throw new InvalidOperationException($"git {string.Join(' ', args)} failed: {result.Error}");
	}

	private sealed class Repo : IDisposable
	{
		public string Root { get; } = Directory.CreateTempSubdirectory("logbook-restore-").FullName;

		public string Bare { get; }

		public string Clone => Path.Combine(Root, "backup-repo");

		public Repo()
		{
			Bare = Path.Combine(Root, "remote.git");
			Git(Root, "init", "--bare", "--quiet", "-b", "main", Bare);
		}

		public Task<GitMirrorResult> MirrorAsync(MigrationBundle bundle, TenantArchiveContent? tenant = null) =>
			new GitMirror(new ProcessRunner()).RunAsync(new GitMirrorRequest(Bare, Clone, TenantId, _ => Task.FromResult(bundle), tenant is null ? null : _ => Task.FromResult<TenantArchiveContent?>(tenant)), CancellationToken.None);

		public string Head() => Git(Root, "--git-dir", Bare, "rev-parse", "main").Trim();

		/// <summary>A fresh clone of the repository at one commit: what a user does to restore.</summary>
		public string Checkout(string commit)
		{
			var folder = Path.Combine(Root, "restore-" + commit[..8]);
			Git(Root, "clone", "--quiet", Bare, folder);
			Git(folder, "checkout", "--quiet", commit);
			return folder;
		}

		public static string ProjectFolder(string checkout, string projectId) => Path.Combine(checkout, TenantId, "projects", projectId);

		public static string TenantFolder(string checkout) => Path.Combine(checkout, TenantId, "tenant");

		/// <summary>An older tool version pushed a commit with a version 2 project folder (the history steps still held hashes).</summary>
		public string CommitVersion2(string projectId)
		{
			var seed = Path.Combine(Root, "seed");
			Git(Root, "clone", "--quiet", Bare, seed);
			Git(seed, "checkout", "--quiet", "-B", "main");
			var folder = Path.Combine(seed, TenantId, "projects", projectId);
			CopyDirectory(ProjectArchiveFixture.Unpack(), folder);
			var manifest = Path.Combine(folder, "manifest.json");
			File.WriteAllText(manifest, File.ReadAllText(manifest).Replace("\"version\": 3", "\"version\": 2", StringComparison.Ordinal));
			Git(seed, "add", "-A");
			Git(seed, "-c", "user.name=old", "-c", "user.email=old@example.com", "commit", "--quiet", "-m", "version 2 era");
			Git(seed, "push", "--quiet", "origin", "HEAD:refs/heads/main");
			return Head();
		}

		public void Dispose() => Directory.Delete(Root, recursive: true);
	}

	private static void CopyDirectory(string source, string target)
	{
		foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
		{
			var destination = Path.Combine(target, Path.GetRelativePath(source, file));
			Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
			File.Copy(file, destination);
		}
	}

	private static MigrationBundle Fixture() => ProjectArchive.Read(ProjectArchiveFixture.Unpack()).Bundle;

	private static string ProjectId(MigrationBundle bundle) => bundle.Chains.Entities.Single(chain => chain.Head.Kind == "project").Head.Id;

	private static CanonicalDelta Baseline(CanonicalDelta old, System.Text.Json.Nodes.JsonObject state)
	{
		var patch = ReverseFieldPatch.Create(state, state, ReversePatchRegistry.For(RevisionPatchRecordKind.Entity));
		return old with { PatchFormat = patch.PatchFormat, ReversePatch = patch.ReversePatch };
	}

	/// <summary>The first issue gets this body as its only revision (the fixture chains have one revision each).</summary>
	private static MigrationBundle WithIssueBody(MigrationBundle bundle, string body)
	{
		var chain = bundle.Chains.Entities.First(item => item.Head.Kind == "issue");
		var head = chain.Head with { Body = body };
		head = head with { ContentHash = ProjectBundle.HeadHash(head) };
		var changed = new CanonicalEntityChain(head, [Baseline(chain.Deltas[0], ProjectBundle.EntityState(head))]);
		return bundle with { Chains = bundle.Chains with { Entities = [.. bundle.Chains.Entities.Select(item => item.Head.Id == head.Id ? changed : item)] } };
	}

	/// <summary>The first issue has two revisions, and each revision holds another secret that the same detector finds.</summary>
	private static MigrationBundle WithTwoSecretRevisions(MigrationBundle bundle)
	{
		var chain = bundle.Chains.Entities.First(item => item.Head.Kind == "issue");
		var first = chain.Head with { Body = $"token {Secret}" };
		first = first with { ContentHash = ProjectBundle.HeadHash(first) };
		var second = first with { Body = $"token {SecondSecret}", Revision = first.Revision + 1 };
		second = second with { ContentHash = ProjectBundle.HeadHash(second) };
		var patch = ReverseFieldPatch.Create(ProjectBundle.EntityState(second), ProjectBundle.EntityState(first), ReversePatchRegistry.For(RevisionPatchRecordKind.Entity));
		var delta = new CanonicalDelta(Guid.NewGuid().ToString(), second.Revision, chain.Deltas[0].Author, chain.Deltas[0].CreatedAt, patch.PatchFormat, patch.ReversePatch);
		var changed = new CanonicalEntityChain(second, [Baseline(chain.Deltas[0], ProjectBundle.EntityState(first)) with { Revision = first.Revision }, delta]);
		return bundle with { Chains = bundle.Chains with { Entities = [.. bundle.Chains.Entities.Select(item => item.Head.Id == second.Id ? changed : item)] } };
	}

	/// <summary>What the mirror writes for a project: the bundle after the redaction. The restore must give back this data.</summary>
	private static MigrationBundle Mirrored(MigrationBundle bundle) => MirrorRedaction.Redact(ProjectBundle.Select(bundle, ProjectId(bundle), includeInstructions: true)).Bundle;

	private static string Records(MigrationBundle bundle)
	{
		var chains = bundle.Chains;
		return JsonSerializer.Serialize(new object[]
		{
			chains.Entities.OrderBy(chain => chain.Head.Id, StringComparer.Ordinal),
			chains.Contexts.OrderBy(chain => chain.Head.Id, StringComparer.Ordinal),
			chains.ContextTerms.OrderBy(chain => chain.Head.Id, StringComparer.Ordinal),
			chains.IssueComments.OrderBy(chain => chain.Head.Id, StringComparer.Ordinal),
			chains.PlanEntries.OrderBy(chain => chain.Head.Id, StringComparer.Ordinal),
			bundle.Relations.OrderBy(relation => $"{relation.FromId}|{relation.ToId}|{relation.Type}", StringComparer.Ordinal),
		}, RpcWire.JsonOptions);
	}

	private static string NewWorkspace()
	{
		var root = Directory.CreateTempSubdirectory("logbook-restore-ws-").FullName;
		File.WriteAllText(Path.Combine(root, "pnpm-workspace.yaml"), "");
		return root;
	}

	/// <summary>The store that receives the import. It checks the bundle as the real store does, and keeps what it received.</summary>
	private static ScriptedStores EmptyTenantStores(MigrationBundle identity, List<MigrationBundle> received, List<TenantArchiveContent>? tenants = null, List<string>? order = null)
	{
		var projectId = ProjectId(identity);
		var chain = identity.Chains.Entities.Single(item => item.Head.Id == projectId).Head;
		var project = new WorkspaceEntity(chain.Id, chain.Reference, chain.ShortReference ?? chain.Reference, chain.Title);
		var stores = new ScriptedStores();
		stores.WorkspaceScript.On(nameof(IWorkspaceInitializer.InitializeAsync), arguments => new InitializedWorkspace((string)arguments[0]!, project, project, false, project, project));
		stores.MigrationScript.On(nameof(IMigrationBundleStore.RestoreProjectAsync), arguments =>
		{
			var bundle = (MigrationBundle)arguments[1]!;
			ProjectBundle.Validate(bundle, ProjectId(bundle));
			received.Add(bundle);
			order?.Add("project");
			return ProjectBundle.ExpectedCounts(bundle);
		});
		stores.MigrationScript.On(nameof(IMigrationBundleStore.CheckTenantContentAsync), arguments =>
		{
			var tenant = (TenantArchiveContent)arguments[2]!;
			order?.Add("check");
			return TenantContentCounts.Of(tenant);
		});
		stores.MigrationScript.On(nameof(IMigrationBundleStore.RestoreTenantContentAsync), arguments =>
		{
			var tenant = (TenantArchiveContent)arguments[2]!;
			tenants?.Add(tenant);
			order?.Add("tenant");
			return TenantContentCounts.Of(tenant);
		});
		return stores;
	}

	private static (int Exit, string Out, string Err) Import(FakeLocalHost host, params string[] args)
	{
		var stdout = new StringWriter();
		var stderr = new StringWriter();
		var exit = CliApp.Run(["import", .. args], stdout, stderr, NewWorkspace(), host.Environment);
		return (exit, stdout.ToString(), stderr.ToString());
	}

	[Test]
	public async Task A_project_folder_of_an_older_commit_imports_with_its_placeholders_and_a_valid_hash_chain()
	{
		using var repo = new Repo();
		var first = WithIssueBody(Fixture(), $"Deploy with token {Secret} now.");
		var second = WithIssueBody(Fixture(), "The text changed and has no secret.");
		await repo.MirrorAsync(first);
		var olderCommit = repo.Head();
		await repo.MirrorAsync(second);
		var newerCommit = repo.Head();
		var received = new List<MigrationBundle>();
		await using var host = await FakeLocalHost.StartAsync(EmptyTenantStores(first, received));

		var older = Import(host, Repo.ProjectFolder(repo.Checkout(olderCommit), ProjectId(first)), "--include-instructions", "--json");
		var newer = Import(host, Repo.ProjectFolder(repo.Checkout(newerCommit), ProjectId(first)), "--include-instructions", "--json");

		await Assert.That(older.Exit).IsEqualTo(0).Because(older.Err);
		await Assert.That(newer.Exit).IsEqualTo(0).Because(newer.Err);
		await Assert.That(received.Count).IsEqualTo(2);
		await Assert.That(Records(received[0])).IsEqualTo(Records(Mirrored(first)));
		await Assert.That(Records(received[1])).IsEqualTo(Records(Mirrored(second)));
		var restoredBody = received[0].Chains.Entities.First(item => item.Head.Kind == "issue").Head.Body;
		await Assert.That(restoredBody).IsEqualTo("Deploy with token [REDACTED:github-token] now.");
		await Assert.That(Records(received[0])).DoesNotContain(Secret);
		await Assert.That(older.Out).DoesNotContain(Secret);
	}

	[Test]
	public async Task A_version_2_era_folder_is_refused_with_a_clear_message_and_a_later_version_3_mirror_folder_imports()
	{
		using var repo = new Repo();
		var bundle = Fixture();
		var version2Commit = repo.CommitVersion2(ProjectId(bundle));
		await repo.MirrorAsync(bundle with { });
		var result = await repo.MirrorAsync(WithIssueBody(bundle, "Changed after the old era."));
		var version3Commit = repo.Head();
		var received = new List<MigrationBundle>();
		await using var host = await FakeLocalHost.StartAsync(EmptyTenantStores(bundle, received));

		var v2Folder = Repo.ProjectFolder(repo.Checkout(version2Commit), ProjectId(bundle));
		var v3Folder = Repo.ProjectFolder(repo.Checkout(version3Commit), ProjectId(bundle));
		var v2 = Import(host, v2Folder, "--json");
		var v3 = Import(host, v3Folder, "--include-instructions", "--json");

		await Assert.That(result.Succeeded).IsTrue();
		await Assert.That(JsonElement.Parse(File.ReadAllText(Path.Combine(v2Folder, "manifest.json"))).GetProperty("version").GetInt32()).IsEqualTo(2);
		await Assert.That(JsonElement.Parse(File.ReadAllText(Path.Combine(v3Folder, "manifest.json"))).GetProperty("version").GetInt32()).IsEqualTo(3);
		await Assert.That(File.ReadAllText(Path.Combine(v3Folder, "manifest.json"))).DoesNotContain("generatedAt");
		await Assert.That(v2.Exit).IsNotEqualTo(0);
		await Assert.That(v2.Out + v2.Err).Contains("Export the project again from the database");
		await Assert.That(v3.Exit).IsEqualTo(0).Because(v3.Err);
		await Assert.That(received.Count).IsEqualTo(1);
		await Assert.That(Records(received[0])).IsEqualTo(Records(Mirrored(WithIssueBody(bundle, "Changed after the old era."))));
	}

	[Test]
	public async Task Two_secrets_that_redact_to_the_same_text_make_equal_revisions_and_the_import_accepts_them()
	{
		using var repo = new Repo();
		var bundle = WithTwoSecretRevisions(Fixture());
		await repo.MirrorAsync(bundle);
		var received = new List<MigrationBundle>();
		await using var host = await FakeLocalHost.StartAsync(EmptyTenantStores(bundle, received));

		var run = Import(host, Repo.ProjectFolder(repo.Checkout(repo.Head()), ProjectId(bundle)), "--include-instructions", "--json");

		await Assert.That(run.Exit).IsEqualTo(0).Because(run.Err);
		var chain = received.Single().Chains.Entities.Single(item => item.Head.Body == "token [REDACTED:github-token]" && item.Head.Revision == 2);
		await Assert.That(chain.Deltas.Count).IsEqualTo(2);
		// Both revisions have the same redacted text, so the reverse patch changes nothing.
		await Assert.That(chain.Deltas.Single(delta => delta.Revision == 2).ReversePatch.Length).IsEqualTo(0);
		await Assert.That(Records(received.Single())).IsEqualTo(Records(Mirrored(bundle)));
	}

	[Test]
	public async Task A_destination_that_refuses_the_restore_gives_a_clear_message_and_no_secret()
	{
		using var repo = new Repo();
		var bundle = WithIssueBody(Fixture(), $"token {Secret}");
		await repo.MirrorAsync(bundle);
		var stores = EmptyTenantStores(bundle, []);
		stores.MigrationScript.On(nameof(IMigrationBundleStore.RestoreProjectAsync), _ => throw new SynchronizeException("The migration target already contains records. Migrate only into an empty tenant."));
		await using var host = await FakeLocalHost.StartAsync(stores);

		var run = Import(host, Repo.ProjectFolder(repo.Checkout(repo.Head()), ProjectId(bundle)), "--include-instructions", "--json");

		await Assert.That(run.Exit).IsEqualTo(1);
		await Assert.That(run.Out).IsEmpty();
		await Assert.That(run.Err).Contains("already contains records").And.DoesNotContain(Secret);
	}

	[Test]
	public async Task A_mirror_folder_without_the_instruction_flag_is_refused_with_the_reason()
	{
		using var repo = new Repo();
		var bundle = Fixture();
		await repo.MirrorAsync(bundle);
		var received = new List<MigrationBundle>();
		await using var host = await FakeLocalHost.StartAsync(EmptyTenantStores(bundle, received));

		var run = Import(host, Repo.ProjectFolder(repo.Checkout(repo.Head()), ProjectId(bundle)), "--json");

		await Assert.That(run.Exit).IsEqualTo(1);
		await Assert.That(run.Err).Contains("--include-instructions");
		await Assert.That(received).IsEmpty();
	}

	private static string Content(TenantArchiveContent tenant) => JsonSerializer.Serialize(tenant, RpcWire.JsonOptions);

	[Test]
	public async Task The_tenant_folder_of_an_older_commit_restores_after_the_project_with_its_placeholders()
	{
		using var repo = new Repo();
		var bundle = Fixture();
		await repo.MirrorAsync(bundle, TenantFixture.WithSecrets());
		var olderCommit = repo.Head();
		await repo.MirrorAsync(bundle, TenantFixture.Clean("Day"));
		var newerCommit = repo.Head();
		var received = new List<MigrationBundle>();
		var tenants = new List<TenantArchiveContent>();
		var order = new List<string>();
		await using var host = await FakeLocalHost.StartAsync(EmptyTenantStores(bundle, received, tenants, order));
		var older = repo.Checkout(olderCommit);
		var newer = repo.Checkout(newerCommit);

		var first = Import(host, Repo.ProjectFolder(older, ProjectId(bundle)), "--include-instructions", "--tenant-folder", Repo.TenantFolder(older), "--json");
		var second = Import(host, Repo.ProjectFolder(newer, ProjectId(bundle)), "--include-instructions", "--tenant-folder", Repo.TenantFolder(newer), "--json");

		await Assert.That(first.Exit).IsEqualTo(0).Because(first.Err);
		await Assert.That(second.Exit).IsEqualTo(0).Because(second.Err);
		await Assert.That(string.Join(",", order)).IsEqualTo("check,project,tenant,check,project,tenant");
		// The data is what the mirror redacted at that commit: the placeholders stay, and the newer commit has the newer data.
		await Assert.That(Content(tenants[0])).IsEqualTo(Content(MirrorRedaction.RedactTenant(TenantFixture.WithSecrets()).Tenant));
		await Assert.That(Content(tenants[1])).IsEqualTo(Content(TenantFixture.Clean("Day")));
		await Assert.That(tenants[0].Themes.Single().Name).IsEqualTo("Night [REDACTED:github-token]");
		await Assert.That(tenants[0].ProjectGroups.Single().Name).IsEqualTo("Shipyard [REDACTED:github-token]");
		await Assert.That(tenants[0].ProjectGroups.Single().Description).IsEqualTo("Umbrella [REDACTED:github-token].");
		await Assert.That(tenants[0].ProjectGroups.Single().ProjectIds).IsEquivalentTo([TenantFixture.GroupProjectIdA, TenantFixture.GroupProjectIdB]);
		await Assert.That(tenants[0].BackgroundImages.Single().Data).IsEquivalentTo(TenantFixture.ImageBytes);
		await Assert.That(first.Out).Contains("\"tenantCounts\"").And.Contains("\"themes\":1").And.Contains("\"projectGroups\":1").And.DoesNotContain(Secret).And.DoesNotContain(TenantFixture.OlderSecret);
		await Assert.That(Content(tenants[0]).Contains(Secret[4..], StringComparison.Ordinal)).IsFalse();
	}

	[Test]
	public async Task A_damaged_or_wrongly_named_tenant_folder_stops_the_import_before_the_project_is_written()
	{
		using var repo = new Repo();
		var bundle = Fixture();
		await repo.MirrorAsync(bundle, TenantFixture.Clean());
		var checkout = repo.Checkout(repo.Head());
		var received = new List<MigrationBundle>();
		var tenants = new List<TenantArchiveContent>();
		await using var host = await FakeLocalHost.StartAsync(EmptyTenantStores(bundle, received, tenants));
		var project = Repo.ProjectFolder(checkout, ProjectId(bundle));

		File.WriteAllText(Path.Combine(Repo.TenantFolder(checkout), "tenant.json"), "{ not json");
		var damaged = Import(host, project, "--include-instructions", "--tenant-folder", Repo.TenantFolder(checkout));
		var misnamed = Import(host, project, "--include-instructions", "--tenant-folder", Path.Combine(checkout, TenantId, "projects"));
		var missing = Import(host, project, "--include-instructions", "--tenant-folder", Path.Combine(checkout, "no-such-folder", "tenant"));

		foreach (var run in new[] { damaged, misnamed, missing })
		{
			await Assert.That(run.Exit).IsEqualTo(1);
			await Assert.That(run.Out).IsEmpty();
		}

		await Assert.That(damaged.Err).Contains("tenant");
		await Assert.That(misnamed.Err).Contains("must be named tenant");
		await Assert.That(received).IsEmpty();
		await Assert.That(tenants).IsEmpty();
	}

	[Test]
	public async Task A_tenant_that_already_has_tenant_data_is_refused_by_the_dry_run_before_the_project_is_written()
	{
		using var repo = new Repo();
		var bundle = Fixture();
		await repo.MirrorAsync(bundle, TenantFixture.Clean());
		var checkout = repo.Checkout(repo.Head());
		var received = new List<MigrationBundle>();
		var tenants = new List<TenantArchiveContent>();
		var stores = EmptyTenantStores(bundle, received, tenants);
		stores.MigrationScript.On(nameof(IMigrationBundleStore.CheckTenantContentAsync), _ => throw new SynchronizeException("The tenant already has tenant-level data. Restore it only into a tenant that has none."));
		await using var host = await FakeLocalHost.StartAsync(stores);

		var run = Import(host, Repo.ProjectFolder(checkout, ProjectId(bundle)), "--include-instructions", "--tenant-folder", Repo.TenantFolder(checkout));

		await Assert.That(run.Exit).IsEqualTo(1);
		await Assert.That(run.Out).IsEmpty();
		await Assert.That(received).IsEmpty();
		await Assert.That(tenants).IsEmpty();
		await Assert.That(run.Err).Contains("already has tenant-level data").And.Contains("Nothing was written");
	}

	[Test]
	public async Task A_tenant_folder_alone_restores_only_the_tenant_data_after_the_dry_run_and_a_refusal_writes_nothing()
	{
		using var repo = new Repo();
		var bundle = Fixture();
		await repo.MirrorAsync(bundle, TenantFixture.WithSecrets());
		var checkout = repo.Checkout(repo.Head());
		var received = new List<MigrationBundle>();
		var tenants = new List<TenantArchiveContent>();
		var order = new List<string>();
		await using var host = await FakeLocalHost.StartAsync(EmptyTenantStores(bundle, received, tenants, order));
		var refusing = EmptyTenantStores(bundle, [], tenants, order);
		refusing.MigrationScript.On(nameof(IMigrationBundleStore.CheckTenantContentAsync), _ => throw new SynchronizeException("The tenant already has tenant-level data."));
		await using var refusingHost = await FakeLocalHost.StartAsync(refusing);

		var run = Import(host, "--tenant-folder", Repo.TenantFolder(checkout), "--json");
		var none = Import(host, "--json");
		var refused = Import(refusingHost, "--tenant-folder", Repo.TenantFolder(checkout));

		await Assert.That(run.Exit).IsEqualTo(0).Because(run.Err);
		await Assert.That(string.Join(",", order)).IsEqualTo("check,tenant");
		await Assert.That(received).IsEmpty();
		await Assert.That(tenants.Single().Themes.Single().Name).IsEqualTo("Night [REDACTED:github-token]");
		await Assert.That(run.Out).Contains("\"tenantCounts\"").And.Contains("\"themes\":1").And.DoesNotContain(Secret);
		await Assert.That(none.Exit).IsEqualTo(1);
		await Assert.That(none.Err).Contains("archive-directory");
		await Assert.That(refused.Exit).IsEqualTo(1);
		await Assert.That(refused.Err).Contains("already has tenant-level data").And.Contains("Nothing was written");
	}

	[Test]
	public async Task A_tenant_that_gains_tenant_data_between_the_dry_run_and_the_restore_says_that_the_project_was_restored_and_the_tenant_data_was_not()
	{
		using var repo = new Repo();
		var bundle = Fixture();
		await repo.MirrorAsync(bundle, TenantFixture.Clean());
		var checkout = repo.Checkout(repo.Head());
		var received = new List<MigrationBundle>();
		var stores = EmptyTenantStores(bundle, received);
		stores.MigrationScript.On(nameof(IMigrationBundleStore.RestoreTenantContentAsync), _ => throw new SynchronizeException("The tenant already has tenant-level data. Restore it only into a tenant that has none."));
		await using var host = await FakeLocalHost.StartAsync(stores);

		var run = Import(host, Repo.ProjectFolder(checkout, ProjectId(bundle)), "--include-instructions", "--tenant-folder", Repo.TenantFolder(checkout));

		await Assert.That(run.Exit).IsEqualTo(1);
		await Assert.That(received.Count).IsEqualTo(1);
		await Assert.That(run.Err).Contains("was restored, but the tenant-level data was not").And.Contains("already has tenant-level data");
	}

	[Test]
	public async Task An_import_without_the_tenant_folder_option_does_not_touch_the_tenant_data_and_prints_the_same_json_as_before()
	{
		using var repo = new Repo();
		var bundle = Fixture();
		await repo.MirrorAsync(bundle, TenantFixture.Clean());
		var received = new List<MigrationBundle>();
		var tenants = new List<TenantArchiveContent>();
		await using var host = await FakeLocalHost.StartAsync(EmptyTenantStores(bundle, received, tenants));

		var run = Import(host, Repo.ProjectFolder(repo.Checkout(repo.Head()), ProjectId(bundle)), "--include-instructions", "--json");

		await Assert.That(run.Exit).IsEqualTo(0).Because(run.Err);
		await Assert.That(tenants).IsEmpty();
		await Assert.That(run.Out).DoesNotContain("tenantCounts");
	}
}
