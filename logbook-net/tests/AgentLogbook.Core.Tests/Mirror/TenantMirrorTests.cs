using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AgentLogbook.Core.Mirror;
using AgentLogbook.Core.RevisionLedger;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.Synchronize;
using AgentLogbook.Testing;

namespace AgentLogbook.Core.Tests.Mirror;

/// <summary>The mirror export of every project of a tenant, without a host. The tenant has two projects that are copies of the archive fixture with other IDs.</summary>
public partial class TenantMirrorTests
{
	private const string TenantId = "tenant-1";

	[GeneratedRegex("[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}")]
	private static partial Regex Guids();

	[GeneratedRegex("([A-Z]+_)([0-9A-Z]{6,26})")]
	private static partial Regex References();

	internal static MigrationBundle Fixture() => ProjectArchive.Read(ProjectArchiveFixture.Unpack()).Bundle;

	private static string Json(MigrationBundle bundle) => JsonSerializer.Serialize(bundle, RpcWire.JsonOptions);

	// Every ID and reference gets a new value, and the content hashes stay valid because they cover only the text.
	internal static MigrationBundle Copy(MigrationBundle bundle, string seed)
	{
		var text = Guids().Replace(Json(bundle), match => new Guid(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(seed + match.Value))[..16]).ToString());
		text = References().Replace(text, match => match.Groups[1].Value + seed.ToUpperInvariant() + match.Groups[2].Value[seed.Length..]);
		var copy = JsonSerializer.Deserialize<MigrationBundle>(text, RpcWire.JsonOptions)!;
		// The first-revision delta of an entity or a comment hashes the state, which holds IDs, so the copy needs new deltas.
		CanonicalDelta Baseline(CanonicalDelta old, System.Text.Json.Nodes.JsonObject state)
		{
			var patch = ReverseFieldPatch.Create(state, state, ReversePatchRegistry.For(RevisionPatchRecordKind.Entity));
			return old with { PatchFormat = patch.PatchFormat, ReversePatch = patch.ReversePatch };
		}

		var chains = copy.Chains;
		return copy with
		{
			Chains = chains with
			{
				Entities = [.. chains.Entities.Select(chain => chain.Deltas.Count == 1 ? new CanonicalEntityChain(chain.Head, [Baseline(chain.Deltas[0], ProjectBundle.EntityState(chain.Head))]) : chain)],
			},
		};
	}

	private static MigrationBundle WithInstructions(MigrationBundle bundle) => bundle with
	{
		Instructions = new MigrationInstructions(
			[
				new MigrationInstructionOverride("skill/tdd", "skill", "My override\n", 2, Sha("My override\n"), "0.1.0"),
				new MigrationInstructionOverride("skill/plan", "skill", "My plan override\n", 1, Sha("My plan override\n"), "0.1.0"),
			],
			[
				new MigrationInstructionFragment("personal/one", 1, "Fragment body\n", Sha("Fragment body\n"), false),
				new MigrationInstructionFragment("personal/two", 3, "Second fragment\n", Sha("Second fragment\n"), false),
			],
			[
				new MigrationInstructionHistoryEntry("skill/tdd", 1, "skill", "Older override\n", Sha("Older override\n"), "0.1.0", false),
				new MigrationInstructionHistoryEntry("skill/plan", 1, "skill", "Older plan override\n", Sha("Older plan override\n"), "0.1.0", false),
			]),
	};

	private static CanonicalDelta Baseline(CanonicalDelta old, System.Text.Json.Nodes.JsonObject state, RevisionPatchRecordKind kind)
	{
		var patch = ReverseFieldPatch.Create(state, state, ReversePatchRegistry.For(kind));
		return old with { PatchFormat = patch.PatchFormat, ReversePatch = patch.ReversePatch };
	}

	// Two records of every list kind in the project, so that each sort rule has something to sort. A clone of a record has a new ID and reference and the same text.
	private static readonly string[] Names = ["one", "two"];

	private static MigrationBundle WithTwoOfEachList(MigrationBundle bundle)
	{
		var chains = bundle.Chains;
		var project = chains.Entities.Single(chain => chain.Head.Kind == "project").Head;
		var issue = chains.Entities.Single(chain => chain.Head.Kind == "issue").Head;
		var author = chains.Users[0].Id;
		var otherAuthor = chains.Entities.Single(chain => chain.Head.Kind == "project").Head.CreatedBy!;
		const string Time = "2026-12-11T00:00:00.000Z";
		var template = chains.IssueComments[0].Deltas[0];
		string NewId(string name) => new Guid(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("extra:" + name))[..16]).ToString();
		var plans = Names.Select(name =>
		{
			var head = new CanonicalPlanEntryHead(NewId("plan" + name), "PLAN_EXTRA" + name.ToUpperInvariant(), null, issue.Id, author, author, "decision", $"Plan body {name}\n", null, [], [], false, 1, "", Time, Time);
			head = head with { ContentHash = ProjectBundle.HeadHash(head) };
			return new CanonicalPlanEntryChain(head, [Baseline(template, ProjectBundle.PlanEntryState(head), RevisionPatchRecordKind.PlanEntry)]);
		}).ToList();
		var observations = Names.Select((name, index) => new CompletionObservation(NewId("obs" + name), issue.Id, index + 1, null, null, null, null, Time, "unknown", null, [])).ToList();
		return bundle with
		{
			Chains = chains with
			{
				Contexts = [.. chains.Contexts, .. chains.Contexts.Select(chain => chain with { Head = chain.Head with { Id = NewId("ctx"), Reference = "CTX_EXTRA", ShortReference = null } })],
				ContextTerms = [.. chains.ContextTerms, .. chains.ContextTerms.Select(chain => chain with { Head = chain.Head with { Id = NewId("term"), Reference = "TERM_EXTRA", ShortReference = null } })],
				IssueComments = [.. chains.IssueComments, .. chains.IssueComments.Select(chain => chain with { Head = chain.Head with { Id = NewId("comment"), Reference = "COM_EXTRA", ShortReference = null } })],
				PlanEntries = plans,
				CompletionObservations = observations,
				Users = [.. chains.Users, new UserDirectoryRecord(otherAuthor, "local:other", "other", Time)],
			},
			IssueBreakdownDrafts =
			[
				new MigrationIssueBreakdownDraft(NewId("draft1"), issue.Id, "draft", "{}", "digest-1", null, "", Time, Time),
				new MigrationIssueBreakdownDraft(NewId("draft2"), issue.Id, "draft", "{}", "digest-2", null, "", Time, Time),
			],
			ProjectSettings = [new MigrationProjectSettings(project.Id, "{\"a\":1}"), new MigrationProjectSettings(project.Id, "{\"b\":2}")],
		};
	}

	private static string Sha(string text) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));

	// A bootstrap project: a generated body and no delta, so the export has to make the baseline delta itself.
	private static MigrationBundle WithBootstrapProject(MigrationBundle bundle)
	{
		var chains = bundle.Chains;
		return bundle with
		{
			Chains = chains with
			{
				Entities = [.. chains.Entities.Select(chain => chain.Head.Kind == "project" ? new CanonicalEntityChain(chain.Head with { BodySource = "generated" }, []) : chain)],
			},
		};
	}

	internal static MigrationBundle Tenant(bool reversed = false)
	{
		var first = WithBootstrapProject(WithTwoOfEachList(WithInstructions(Fixture())));
		var second = Copy(first, "b1");
		return reversed ? Merge(second, first, reverse: true) : Merge(first, second, reverse: false);
	}

	internal static MigrationBundle Merge(MigrationBundle left, MigrationBundle right, bool reverse)
	{
		IReadOnlyList<T> Both<T>(IEnumerable<T> a, IEnumerable<T> b) => reverse ? [.. a.Concat(b).Reverse()] : [.. a.Concat(b)];
		var l = left.Chains;
		var r = right.Chains;
		return new MigrationBundle(
			new CanonicalChainBundle(
				Both(l.Entities, r.Entities), Both(l.Contexts, r.Contexts), Both(l.ContextTerms, r.ContextTerms), Both(l.IssueComments, r.IssueComments), Both(l.PlanEntries, r.PlanEntries),
				Both(l.CompletionObservations ?? [], r.CompletionObservations ?? []), Both(l.Users, r.Users)),
			Both(left.Relations, right.Relations),
			Both(left.IssueBreakdownDrafts, right.IssueBreakdownDrafts),
			Both(left.ProjectSettings, right.ProjectSettings),
			// Both copies hold the same personal instructions: they belong to the tenant owner.
			reverse ? new MigrationInstructions([.. left.Instructions.Overrides.Reverse()], [.. left.Instructions.PersonalFragments.Reverse()], [.. left.Instructions.History.Reverse()]) : left.Instructions);
	}

	private static string NewFolder() => Directory.CreateTempSubdirectory("logbook-mirror-").FullName;

	private static Dictionary<string, byte[]> Snapshot(string root) =>
		Directory.GetFiles(root, "*", SearchOption.AllDirectories).ToDictionary(file => Path.GetRelativePath(root, file).Replace('\\', '/'), File.ReadAllBytes, StringComparer.Ordinal);

	private static string ProjectFolder(string root, string projectId) => Path.Combine(root, TenantId, "projects", projectId);

	/// <summary>Breaks the history of the first issue of a project: its newest patch is cut off, so it cannot be applied.</summary>
	internal static MigrationBundle WithBrokenChain(MigrationBundle bundle, string projectId, out string reference)
	{
		var target = bundle.Chains.Entities.First(chain => chain.Head.Kind == "issue" && chain.Head.ProjectId == projectId);
		reference = target.Head.Reference;
		var newest = target.Deltas.MaxBy(delta => delta.Revision)!;
		var broken = new CanonicalEntityChain(target.Head, [.. target.Deltas.Select(delta => delta == newest ? delta with { ReversePatch = [1, 1, 100] } : delta)]);
		return bundle with { Chains = bundle.Chains with { Entities = [.. bundle.Chains.Entities.Select(chain => chain.Head.Id == target.Head.Id ? broken : chain)] } };
	}

	/// <summary>Changes the body of the first issue of a project and leaves its content hash as it was, so the stored hash no longer matches the text.</summary>
	internal static MigrationBundle WithStaleContentHash(MigrationBundle bundle, string projectId, out string reference)
	{
		var target = bundle.Chains.Entities.First(chain => chain.Head.Kind == "issue" && chain.Head.ProjectId == projectId);
		reference = target.Head.Reference;
		var stale = new CanonicalEntityChain(target.Head with { Body = target.Head.Body + "\nChanged without a new hash." }, target.Deltas);
		return bundle with { Chains = bundle.Chains with { Entities = [.. bundle.Chains.Entities.Select(chain => chain.Head.Id == target.Head.Id ? stale : chain)] } };
	}

	internal static IReadOnlyList<string> ProjectIdsOf(MigrationBundle bundle) =>
		[.. bundle.Chains.Entities.Where(chain => chain.Head.Kind == "project").Select(chain => chain.Head.Id).Order(StringComparer.Ordinal)];

	[Test]
	public async Task A_project_that_cannot_be_exported_is_named_with_the_broken_record_and_the_other_projects_are_still_prepared_and_written()
	{
		var tenant = Tenant();
		var ids = ProjectIdsOf(tenant);
		var broken = WithBrokenChain(tenant, ids[1], out var reference);
		var root = NewFolder();

		var prepared = TenantMirror.Prepare(broken, TenantId);
		var result = TenantMirror.Export(prepared, root);

		await Assert.That(prepared.Failures.Select(failure => failure.ProjectId)).IsEquivalentTo([ids[1]]);
		await Assert.That(prepared.Failures[0].Message).StartsWith($"Project {ids[1]} cannot be mirrored: Malformed reverse field patch: payload is out of range.")
			.And.Contains($"Record: {reference} (issue), revision ");
		await Assert.That(prepared.AllProjectsFailed).IsFalse();
		await Assert.That(result.ProjectIds).IsEquivalentTo([ids[0]]);
		await Assert.That(result.SkippedProjects.Select(failure => failure.ProjectId)).IsEquivalentTo([ids[1]]);
		await Assert.That(Directory.Exists(ProjectFolder(root, ids[0]))).IsTrue();
		await Assert.That(Directory.Exists(ProjectFolder(root, ids[1]))).IsFalse();
		var strict = Assert.Throws<ArchiveException>(() => TenantMirror.Export(broken, TenantId, NewFolder()));
		await Assert.That(strict.Message).IsEqualTo(prepared.Failures[0].Message);
	}

	[Test]
	public async Task A_redaction_that_fails_for_one_project_skips_that_project_alone_and_names_it()
	{
		var tenant = Tenant();
		var ids = ProjectIdsOf(tenant);
		var prepared = TenantMirror.Prepare(tenant, TenantId, project =>
			project.Chains.Entities.Any(chain => chain.Head.ProjectId == ids[1] || chain.Head.Id == ids[1])
				? throw new SynchronizeException("The redaction refused a record. Record: ISS_TEST, revision 2.")
				: MirrorRedaction.Redact(project));

		await Assert.That(prepared.Failures.Select(failure => failure.ProjectId)).IsEquivalentTo([ids[1]]);
		await Assert.That(prepared.Failures[0].Message).IsEqualTo($"Project {ids[1]} cannot be mirrored: The redaction refused a record. Record: ISS_TEST, revision 2.");
		await Assert.That(prepared.Selected.Select(item => item.Id)).IsEquivalentTo([ids[0]]);
		await Assert.That(prepared.AllProjectsFailed).IsFalse();
	}

	[Test]
	public async Task A_relation_to_a_record_of_another_project_names_both_ends_with_reference_kind_and_project()
	{
		var tenant = Tenant();
		var ids = ProjectIdsOf(tenant);
		var inFirst = tenant.Chains.Entities.First(chain => chain.Head.ProjectId == ids[0] && chain.Head.Kind == "issue").Head;
		var secondIds = tenant.Chains.Entities.Where(chain => chain.Head.ProjectId == ids[1]).Select(chain => chain.Head.Id).ToHashSet();
		var relation = tenant.Relations.First(item => secondIds.Contains(item.FromId) && item.Type == "tracks");
		var crossed = tenant with { Relations = [.. tenant.Relations.Select(item => item == relation ? item with { ToId = inFirst.Id } : item)] };
		var from = tenant.Chains.Entities.First(chain => chain.Head.Id == relation.FromId).Head;

		var prepared = TenantMirror.Prepare(crossed, TenantId);

		// A relation between two projects breaks both of them: each project sees one end only.
		await Assert.That(prepared.Failures.Select(failure => failure.ProjectId)).IsEquivalentTo([ids[0], ids[1]]);
		await Assert.That(prepared.Failures.Single(failure => failure.ProjectId == ids[1]).Message).Contains("Invalid or external project relation: ")
			.And.Contains($"From: {from.Reference} ({from.Kind}, project {ids[1]}).")
			.And.Contains($"To: {inFirst.Reference} ({inFirst.Kind}, project {ids[0]}).");
	}

	[Test]
	public async Task Two_exports_of_the_same_tenant_in_two_folders_have_the_same_bytes_in_every_file()
	{
		var first = NewFolder();
		var second = NewFolder();

		TenantMirror.Export(Tenant(), TenantId, first);
		// The second run gets the records in the opposite order, as another database page order could give.
		TenantMirror.Export(Tenant(reversed: true), TenantId, second);

		var left = Snapshot(first);
		var right = Snapshot(second);
		await Assert.That(left.Keys.Order(StringComparer.Ordinal)).IsEquivalentTo(right.Keys.Order(StringComparer.Ordinal));
		await Assert.That(left.Count).IsGreaterThan(30);
		foreach (var (name, bytes) in left)
		{
			await Assert.That(right[name].SequenceEqual(bytes)).IsTrue();
		}

		// A history step holds only its reverse patch: no file has a hash member in a step.
		var jsonText = left.Where(file => file.Key.EndsWith(".json", StringComparison.Ordinal)).Select(file => System.Text.Encoding.UTF8.GetString(file.Value)).ToList();
		await Assert.That(jsonText.Any(text => text.Contains("sourceHash", StringComparison.Ordinal) || text.Contains("targetHash", StringComparison.Ordinal))).IsFalse();
	}

	[Test]
	public async Task Every_project_is_exported_with_instructions_history_and_no_generated_time()
	{
		var tenant = Tenant();
		var root = NewFolder();

		var result = TenantMirror.Export(tenant, TenantId, root);

		var projects = tenant.Chains.Entities.Where(chain => chain.Head.Kind == "project").ToList();
		await Assert.That(projects.Count).IsEqualTo(2);
		await Assert.That(result.ProjectIds.SequenceEqual(projects.Select(chain => chain.Head.Id).Order(StringComparer.Ordinal))).IsTrue();
		foreach (var project in projects)
		{
			var folder = ProjectFolder(root, project.Head.Id);
			var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "manifest.json")))!.AsObject();
			await Assert.That(manifest.ContainsKey("generatedAt")).IsFalse();
			await Assert.That(manifest["version"]!.GetValue<int>()).IsEqualTo(3);
			await Assert.That(manifest["instructionsIncluded"]!.GetValue<bool>()).IsTrue();
			await Assert.That(Directory.GetFiles(Path.Combine(folder, "instructions"), "*.md", SearchOption.AllDirectories).Length).IsEqualTo(6);
			// No copy of the texts: the manifest holds a hash for each document, and the plan entries of one plan share one file.
			await Assert.That(Directory.Exists(Path.Combine(folder, "history"))).IsFalse();
			await Assert.That(manifest["documents"]!.AsArray().All(document => document!["originalHash"]!.GetValue<string>().Length == 64)).IsTrue();
		}
	}

	[Test]
	public async Task A_mirror_folder_is_a_valid_archive_that_import_reads_back()
	{
		var tenant = Tenant();
		var root = NewFolder();
		TenantMirror.Export(tenant, TenantId, root);
		var projectId = tenant.Chains.Entities.First(chain => chain.Head.Kind == "project").Head.Id;

		var archive = ProjectArchive.Read(ProjectFolder(root, projectId));

		await Assert.That(archive.Manifest.Version).IsEqualTo(3);
		await Assert.That(archive.Manifest.ProjectId).IsEqualTo(projectId);
		await Assert.That(archive.EditedReferences).IsEmpty();
		await Assert.That(archive.Tenant).IsNull();
		await Assert.That(archive.Bundle.Instructions.Overrides.Single(item => item.ItemKey == "skill/tdd").Body).IsEqualTo("My override\n");
		await Assert.That(archive.Bundle.Chains.Entities.Count).IsEqualTo(4);
	}

	[Test]
	public async Task A_change_in_one_project_changes_only_the_folder_of_that_project()
	{
		var tenant = Tenant();
		var first = NewFolder();
		var second = NewFolder();
		var projects = tenant.Chains.Entities.Where(chain => chain.Head.Kind == "project").Select(chain => chain.Head.Id).Order(StringComparer.Ordinal).ToList();
		var changedId = projects[1];
		var changedIds = tenant.Chains.Entities.Where(chain => chain.Head.ProjectId == changedId).Select(chain => chain.Head.Id).ToHashSet();
		var changed = tenant with
		{
			Relations = [.. tenant.Relations.Select(relation => changedIds.Contains(relation.FromId) && changedIds.Contains(relation.ToId) && relation.Type == "tracks" ? relation with { CreatedAt = "2027-01-01T00:00:00.000Z" } : relation)],
		};

		TenantMirror.Export(tenant, TenantId, first);
		TenantMirror.Export(changed, TenantId, second);

		var left = Snapshot(first);
		var right = Snapshot(second);
		var differing = left.Keys.Where(name => !right[name].SequenceEqual(left[name])).ToList();
		await Assert.That(differing).IsNotEmpty();
		await Assert.That(differing.All(name => name.StartsWith($"{TenantId}/projects/{changedId}/", StringComparison.Ordinal))).IsTrue();
		await Assert.That(left.Keys.Order(StringComparer.Ordinal)).IsEquivalentTo(right.Keys.Order(StringComparer.Ordinal));
	}

	[Test]
	public async Task A_run_over_an_existing_mirror_replaces_a_project_folder_and_keeps_the_other_folders()
	{
		var tenant = Tenant();
		var root = NewFolder();
		TenantMirror.Export(tenant, TenantId, root);
		var before = Snapshot(root);
		var projectId = tenant.Chains.Entities.First(chain => chain.Head.Kind == "project").Head.Id;
		File.WriteAllText(Path.Combine(ProjectFolder(root, projectId), "stale.md"), "old");
		Directory.CreateDirectory(Path.Combine(root, TenantId, "projects", ".logbook-export-leftover"));

		TenantMirror.Export(tenant, TenantId, root);

		var after = Snapshot(root);
		await Assert.That(after.Keys.Order(StringComparer.Ordinal)).IsEquivalentTo(before.Keys.Order(StringComparer.Ordinal));
		foreach (var (name, bytes) in before)
		{
			await Assert.That(after[name].SequenceEqual(bytes)).IsTrue();
		}
		await Assert.That(Directory.GetDirectories(Path.Combine(root, TenantId, "projects")).Length).IsEqualTo(2);
		await Assert.That(Directory.GetFileSystemEntries(Path.Combine(root, TenantId, "projects"), ".logbook-*")).IsEmpty();
	}

	[Test]
	public async Task A_project_that_was_deleted_is_not_exported()
	{
		var tenant = Tenant();
		var deleted = tenant.Chains.Entities.Where(chain => chain.Head.Kind == "project").Select(chain => chain.Head.Id).Order(StringComparer.Ordinal).Last();
		tenant = tenant with
		{
			Chains = tenant.Chains with { Entities = [.. tenant.Chains.Entities.Select(chain => chain.Head.Id == deleted ? new CanonicalEntityChain(chain.Head with { Tombstone = true }, chain.Deltas) : chain)] },
		};
		var root = NewFolder();

		var result = TenantMirror.Export(tenant, TenantId, root);

		await Assert.That(result.ProjectIds.Count).IsEqualTo(1);
		await Assert.That(Directory.Exists(ProjectFolder(root, deleted))).IsFalse();
	}

	[Test]
	[Arguments("")]
	[Arguments("..")]
	[Arguments("a/b")]
	[Arguments("a\\b")]
	[Arguments(".hidden")]
	[Arguments("tenant-1\n")]
	[Arguments(null)]
	public async Task A_tenant_id_that_is_not_a_safe_folder_name_is_refused(string? tenantId)
	{
		var root = NewFolder();

		var failure = Assert.Throws<ArchiveException>(() => TenantMirror.Export(Tenant(), tenantId!, root));

		await Assert.That(failure.Message).IsEqualTo("The tenant ID is not a safe folder name.");
		await Assert.That(Directory.GetFileSystemEntries(root)).IsEmpty();
	}

	[Test]
	public async Task The_normal_export_writes_generated_at_and_version_3()
	{
		var source = ProjectArchive.Read(ProjectArchiveFixture.Unpack());
		var output = Path.Combine(NewFolder(), "written");

		ProjectArchive.Write(source.Bundle, source.Manifest.ProjectId, output, Path.GetTempPath(), includeInstructions: false, force: false);

		var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(output, "manifest.json")))!;
		await Assert.That(manifest["generatedAt"]!.GetValue<string>()).Matches("^\\d{4}-\\d{2}-\\d{2}T.*Z$");
		await Assert.That(manifest["version"]!.GetValue<int>()).IsEqualTo(3);
	}

	[Test]
	public async Task A_damaged_project_stops_the_run_before_any_project_is_written()
	{
		var tenant = Tenant();
		var root = NewFolder();
		TenantMirror.Export(tenant, TenantId, root);
		var before = Snapshot(root);
		var ids = tenant.Chains.Entities.Where(chain => chain.Head.Kind == "project").Select(chain => chain.Head.Id).Order(StringComparer.Ordinal).ToList();
		// The first project changes, and the second project breaks the history of its issue.
		var firstIds = tenant.Chains.Entities.Where(chain => chain.Head.ProjectId == ids[0]).Select(chain => chain.Head.Id).ToHashSet();
		var changed = tenant with
		{
			Relations = [.. tenant.Relations.Select(relation => firstIds.Contains(relation.FromId) && relation.Type == "tracks" ? relation with { CreatedAt = "2027-01-01T00:00:00.000Z" } : relation)],
			Chains = tenant.Chains with
			{
				Entities = [.. tenant.Chains.Entities.Select(chain => chain.Head.ProjectId == ids[1] && chain.Head.Kind == "issue" ? new CanonicalEntityChain(chain.Head with { ContentHash = new string('0', 64) }, chain.Deltas) : chain)],
			},
		};

		var failure = Assert.Throws<ArchiveException>(() => TenantMirror.Export(changed, TenantId, root));

		await Assert.That(failure.Message).StartsWith($"Project {ids[1]} cannot be mirrored: ");
		var after = Snapshot(root);
		await Assert.That(after.Keys.Order(StringComparer.Ordinal)).IsEquivalentTo(before.Keys.Order(StringComparer.Ordinal));
		foreach (var (name, bytes) in before)
		{
			await Assert.That(after[name].SequenceEqual(bytes)).IsTrue();
		}
	}

	[Test]
	[Arguments("../escape")]
	[Arguments("not-a-uuid")]
	[Arguments("9E4D3F73-ED59-4D04-B843-DA7415C67B75")]
	public async Task A_project_id_that_is_not_a_lower_case_uuid_is_refused(string projectId)
	{
		var tenant = Tenant();
		tenant = tenant with
		{
			Chains = tenant.Chains with { Entities = [.. tenant.Chains.Entities.Select(chain => chain.Head.Kind == "project" ? chain with { Head = chain.Head with { Id = projectId } } : chain)] },
		};
		var root = NewFolder();

		var failure = Assert.Throws<ArchiveException>(() => TenantMirror.Export(tenant, TenantId, root));

		await Assert.That(failure.Message).IsEqualTo("A project ID is not a lower-case UUID.");
		await Assert.That(Directory.GetFileSystemEntries(root)).IsEmpty();
		await Assert.That(Directory.Exists(Path.Combine(Path.GetDirectoryName(root)!, "escape"))).IsFalse();
	}

	[Test]
	public async Task A_mirror_write_with_a_tenant_section_is_refused()
	{
		var source = ProjectArchive.Read(ProjectArchiveFixture.Unpack());
		var output = Path.Combine(NewFolder(), "written");

		var failure = Assert.Throws<ArchiveException>(() => ProjectArchive.Write(
			source.Bundle, source.Manifest.ProjectId, output, Path.GetTempPath(), includeInstructions: false, force: false, tenant: new TenantArchiveContent([], [], [], [], [], []), mirror: true));

		await Assert.That(failure.Message).IsEqualTo("A mirror archive has no tenant section.");
		await Assert.That(Directory.Exists(output)).IsFalse();
	}

	[Test]
	[Arguments("tenant")]
	[Arguments("projects")]
	public async Task A_tenant_or_projects_folder_that_is_a_link_is_refused_and_nothing_is_written_through_it(string linked)
	{
		var root = NewFolder();
		var outside = NewFolder();
		var tenantFolder = Path.Combine(root, TenantId);
		if (linked == "tenant")
		{
			CreateDirectorySymbolicLinkOrSkip(tenantFolder, outside);
		}
		else
		{
			Directory.CreateDirectory(tenantFolder);
			CreateDirectorySymbolicLinkOrSkip(Path.Combine(tenantFolder, "projects"), outside);
		}

		var failure = Assert.Throws<ArchiveException>(() => TenantMirror.Export(Tenant(), TenantId, root));

		await Assert.That(failure.Message).IsEqualTo("A mirror folder must not be a link or a file.");
		await Assert.That(Directory.GetFileSystemEntries(outside)).IsEmpty();
	}

	[Test]
	public async Task A_project_folder_that_is_a_link_is_refused()
	{
		var tenant = Tenant();
		var root = NewFolder();
		var outside = NewFolder();
		var projectId = tenant.Chains.Entities.First(chain => chain.Head.Kind == "project").Head.Id;
		Directory.CreateDirectory(Path.Combine(root, TenantId, "projects"));
		CreateDirectorySymbolicLinkOrSkip(ProjectFolder(root, projectId), outside);

		var failure = Assert.Throws<ArchiveException>(() => TenantMirror.Export(tenant, TenantId, root));

		await Assert.That(failure.Message).IsEqualTo("The mirror folder of the project is a link or a file and cannot be replaced.");
		await Assert.That(Directory.GetFileSystemEntries(outside)).IsEmpty();
	}

	[Test]
	[Arguments("<<<<<<< HEAD\n{}\n=======\n{}\n>>>>>>> branch\n")]
	[Arguments("")]
	public async Task A_project_folder_with_an_unreadable_manifest_is_replaced(string oldManifest)
	{
		var tenant = Tenant();
		var root = NewFolder();
		TenantMirror.Export(tenant, TenantId, root);
		var expected = Snapshot(root);
		var projectId = tenant.Chains.Entities.First(chain => chain.Head.Kind == "project").Head.Id;
		File.WriteAllText(Path.Combine(ProjectFolder(root, projectId), "manifest.json"), oldManifest);

		TenantMirror.Export(tenant, TenantId, root);

		var after = Snapshot(root);
		await Assert.That(after.Keys.Order(StringComparer.Ordinal)).IsEquivalentTo(expected.Keys.Order(StringComparer.Ordinal));
		foreach (var (name, bytes) in expected)
		{
			await Assert.That(after[name].SequenceEqual(bytes)).IsTrue();
		}
	}

	[Test]
	public async Task A_mirror_root_that_does_not_exist_is_created_even_when_several_levels_are_missing()
	{
		var root = Path.Combine(NewFolder(), "a", "b", "mirror");

		var result = TenantMirror.Export(Tenant(), TenantId, root);

		await Assert.That(result.ProjectIds.Count).IsEqualTo(2);
		await Assert.That(File.Exists(Path.Combine(ProjectFolder(root, result.ProjectIds[0]), "manifest.json"))).IsTrue();
	}

	[Test]
	public async Task A_mirror_root_that_is_a_file_gives_a_clear_error()
	{
		var root = Path.Combine(NewFolder(), "file");
		File.WriteAllText(root, "x");

		var failure = Assert.Throws<ArchiveException>(() => TenantMirror.Export(Tenant(), TenantId, root));

		await Assert.That(failure.Message).IsEqualTo("The mirror folder cannot be created.");
	}

	private static void CreateDirectorySymbolicLinkOrSkip(string path, string pathToTarget)
	{
		try
		{
			Directory.CreateSymbolicLink(path, pathToTarget);
		}
		catch (Exception exception) when (OperatingSystem.IsWindows()
			&& (exception is UnauthorizedAccessException || (exception is IOException && (exception.HResult & 0xFFFF) == 1314)))
		{
			Skip.Test("Symbolic link creation requires Developer Mode or Administrator privileges on Windows.");
		}
	}
}
