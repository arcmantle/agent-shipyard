using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Core.ProjectGroups;
using AgentLogbook.Core.RevisionLedger;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.Synchronize;
using AgentLogbook.Testing;

namespace AgentLogbook.Core.Tests.Synchronize;

/// <summary>Archive version 3: the tenant-level section next to the project, history steps without hashes, and the refusal of versions 1 and 2.</summary>
public class ArchiveVersion2Tests
{
	private const string ScriptId = "5a1f0f55-3b0e-4a39-9d1a-7d2c1c1d0001";
	private const string ImageId = "5a1f0f55-3b0e-4a39-9d1a-7d2c1c1d0002";
	private const string ThemeId = "5a1f0f55-3b0e-4a39-9d1a-7d2c1c1d0003";
	private const string ContextId = "5a1f0f55-3b0e-4a39-9d1a-7d2c1c1d0004";
	private const string TermId = "5a1f0f55-3b0e-4a39-9d1a-7d2c1c1d0005";
	private const string UserId = "5a1f0f55-3b0e-4a39-9d1a-7d2c1c1d0006";
	private const string Stamp = "2026-12-10T01:23:19.741Z";
	private static readonly byte[] ImageBytes = [0x89, 0x50, 0x4E, 0x47, 0x00, 0xFF, 0x10, 0x80];

	private static CanonicalDelta Baseline(System.Text.Json.Nodes.JsonObject state, RevisionPatchRecordKind kind)
	{
		var patch = ReverseFieldPatch.Create(state, state, ReversePatchRegistry.For(kind));
		return new CanonicalDelta("5a1f0f55-3b0e-4a39-9d1a-7d2c1c1d0010", 1, UserId, Stamp, patch.PatchFormat, patch.ReversePatch);
	}

	private static CanonicalContextChain ContextChain()
	{
		var head = new CanonicalContextHead(ContextId, "CTX_SHARED", null, UserId, UserId, "shared", null, "Shared glossary", "Shared terms.", 1, "", Stamp, Stamp);
		head = head with { ContentHash = ProjectBundle.HeadHash(head) };
		return new CanonicalContextChain(head, [Baseline(ProjectBundle.ContextState(head), RevisionPatchRecordKind.Context)]);
	}

	private static CanonicalContextTermChain TermChain()
	{
		var head = new CanonicalContextTermHead(TermId, "TERM_SHARED", null, UserId, UserId, "shared", "Mirror", "A copy in git.", ["backup"], false, 1, "", Stamp, Stamp);
		head = head with { ContentHash = ProjectBundle.HeadHash(head) };
		return new CanonicalContextTermChain(head, [Baseline(ProjectBundle.TermState(head), RevisionPatchRecordKind.ContextTerm)]);
	}

	private static TenantArchiveContent Tenant() => new(
		[new ArchiveTheme(ThemeId, "Night", "night", "dark", false, true, """{"--accent":"#112233"}""", "image", ImageId, ScriptId, """{"speed":2}""", 0.5, 4, 0.9, 8, Stamp, Stamp)],
		[new ArchiveCanvasScript(ScriptId, "Waves", "waves", "A script.", "export default () => {};\n", false, Stamp, Stamp)],
		[new ArchiveBackgroundImage(ImageId, "sky.png", "image/png", Stamp, ImageBytes)],
		[ContextChain()],
		[TermChain()],
		[new UserDirectoryRecord(UserId, "subject-1", "A user", Stamp)],
		[
			new ProjectGroupRecord(TenantFixture.GroupId, "Shipyard", "Umbrella group.", "blue", "ship", -1, [TenantFixture.GroupProjectIdA, TenantFixture.GroupProjectIdB], Stamp, Stamp),
			new ProjectGroupRecord("5a1f0f55-3b0e-4a39-9d1a-7d2c1c1d000a", "Empty", null, "slate", "layers", 2, [], Stamp, Stamp),
		]);

	private static string Json(TenantArchiveContent tenant) => JsonSerializer.Serialize(tenant, RpcWire.JsonOptions);

	private static string WriteWithTenant(out ProjectArchiveContent source)
	{
		source = ProjectArchive.Read(ProjectArchiveFixture.Unpack());
		var output = Path.Combine(Directory.CreateTempSubdirectory("logbook-archive-v2-").FullName, "written");
		ProjectArchive.Write(source.Bundle, source.Manifest.ProjectId, output, Path.GetTempPath(), includeInstructions: false, force: false, tenant: Tenant());
		return output;
	}

	[Test]
	public async Task A_tenant_section_round_trips_themes_scripts_images_and_terms_as_version_3()
	{
		var output = WriteWithTenant(out var source);

		var again = ProjectArchive.Read(output);

		await Assert.That(again.Tenant).IsNotNull();
		await Assert.That(Json(again.Tenant!)).IsEqualTo(Json(Tenant()));
		await Assert.That(again.Tenant!.BackgroundImages.Single().Data).IsEquivalentTo(ImageBytes);
		await Assert.That(again.Manifest.Version).IsEqualTo(3);
		await Assert.That(JsonNode.Parse(File.ReadAllText(Path.Combine(output, "manifest.json")))!["version"]!.GetValue<int>()).IsEqualTo(3);
		await Assert.That(JsonSerializer.Serialize(again.Bundle, RpcWire.JsonOptions)).IsEqualTo(JsonSerializer.Serialize(source.Bundle, RpcWire.JsonOptions));
	}

	[Test]
	public async Task A_background_image_is_a_file_and_the_archive_has_no_settings_or_project_list()
	{
		var output = WriteWithTenant(out _);

		var images = Directory.GetFiles(Path.Combine(output, "tenant", "backgrounds"));

		await Assert.That(images.Length).IsEqualTo(1);
		await Assert.That(File.ReadAllBytes(images[0])).IsEquivalentTo(ImageBytes);
		await Assert.That(Directory.GetFiles(Path.Combine(output, "tenant", "canvasScripts")).Single()).EndsWith(".ts");
		await Assert.That(File.Exists(Path.Combine(output, "user-settings.json"))).IsFalse();
		await Assert.That(File.Exists(Path.Combine(output, "projects.json"))).IsFalse();
		await Assert.That(File.Exists(Path.Combine(output, "tenant", "user-settings.json"))).IsFalse();
		await Assert.That(File.Exists(Path.Combine(output, "tenant", "projects.json"))).IsFalse();
	}

	[Test]
	public async Task A_write_without_a_tenant_section_is_version_3_with_no_tenant()
	{
		var source = ProjectArchive.Read(ProjectArchiveFixture.Unpack());
		var output = Path.Combine(Directory.CreateTempSubdirectory("logbook-archive-v1-").FullName, "written");

		ProjectArchive.Write(source.Bundle, source.Manifest.ProjectId, output, Path.GetTempPath(), includeInstructions: false, force: false);
		var again = ProjectArchive.Read(output);

		await Assert.That(JsonNode.Parse(File.ReadAllText(Path.Combine(output, "manifest.json")))!["version"]!.GetValue<int>()).IsEqualTo(3);
		await Assert.That(again.Tenant).IsNull();
		await Assert.That(again.Manifest.Version).IsEqualTo(3);
		await Assert.That(Directory.Exists(Path.Combine(output, "tenant"))).IsFalse();
	}

	[Test]
	public async Task The_version_3_fixture_imports_without_error()
	{
		var archive = ProjectArchive.Read(ProjectArchiveFixture.Unpack());

		await Assert.That(archive.Manifest.Version).IsEqualTo(3);
		await Assert.That(archive.Tenant).IsNull();
		await Assert.That(archive.Bundle.Chains.Entities.Count).IsEqualTo(4);
	}

	[Test]
	public async Task The_version_3_fixture_with_a_tenant_section_imports_without_error()
	{
		var archive = ProjectArchive.Read(ProjectArchiveFixture.Unpack("project-archive-tenant.json"));

		await Assert.That(archive.Manifest.Version).IsEqualTo(3);
		await Assert.That(archive.Bundle.Chains.Entities.Count).IsEqualTo(4);
		await Assert.That(archive.Tenant!.Themes.Count).IsEqualTo(1);
		await Assert.That(archive.Tenant.CanvasScripts.Single().SourceTs).IsEqualTo("export default () => {};\n");
		await Assert.That(archive.Tenant.BackgroundImages.Single().Data.Length).IsGreaterThan(0);
		await Assert.That(archive.Tenant.ContextTerms.Single().Head.Term).IsEqualTo("Mirror");
		await Assert.That(archive.Tenant.ProjectGroups).IsEmpty();
	}

	[Test]
	[Arguments(0)]
	[Arguments(4)]
	[Arguments(99)]
	public async Task An_unknown_version_is_refused_with_the_supported_version(int version)
	{
		var root = Directory.CreateTempSubdirectory("logbook-archive-unknown-").FullName;
		File.WriteAllText(Path.Combine(root, "manifest.json"), $$"""{"format":"agent-logbook-project","version":{{version}}}""");

		var failure = Assert.Throws<ArchiveException>(() => ProjectArchive.Read(root));

		await Assert.That(failure.Message).IsEqualTo(version < 1
			? "Invalid project archive: manifest.json: expected the format \"agent-logbook-project\" and a positive integer version."
			: $"Unsupported project archive version: {version}. Supported version: 3.");
	}

	[Test]
	[Arguments(1)]
	[Arguments(2)]
	public async Task An_archive_of_version_1_or_2_is_refused_with_a_message_that_says_to_export_again_from_the_database(int version)
	{
		var root = Directory.CreateTempSubdirectory("logbook-archive-old-").FullName;
		File.WriteAllText(Path.Combine(root, "manifest.json"), $$"""{"format":"agent-logbook-project","version":{{version}}}""");

		var failure = Assert.Throws<ArchiveException>(() => ProjectArchive.Read(root));

		await Assert.That(failure.Message).IsEqualTo(
			$"Unsupported project archive version: {version}. Archive versions 1 and 2 cannot be read: their history steps hold hashes that are no longer used. Export the project again from the database. Supported version: 3.");
	}

	[Test]
	public async Task A_tenant_file_path_outside_the_tenant_folders_is_refused()
	{
		var output = WriteWithTenant(out _);
		var path = Path.Combine(output, "tenant", "tenant.json");
		var tenant = JsonNode.Parse(File.ReadAllText(path))!;
		tenant["backgroundImages"]![0]!["file"] = "structure.json";
		File.WriteAllText(path, tenant.ToJsonString());

		var failure = Assert.Throws<ArchiveException>(() => ProjectArchive.Read(output));

		await Assert.That(failure.Message).IsEqualTo("Invalid tenant archive path: structure.json.");
	}

	[Test]
	public async Task A_theme_that_names_a_missing_script_or_image_is_refused()
	{
		var output = WriteWithTenant(out _);
		var path = Path.Combine(output, "tenant", "tenant.json");
		var tenant = JsonNode.Parse(File.ReadAllText(path))!;
		tenant["themes"]![0]!["canvasScriptId"] = "5a1f0f55-3b0e-4a39-9d1a-7d2c1c1d0099";
		File.WriteAllText(path, tenant.ToJsonString());

		var failure = Assert.Throws<ArchiveException>(() => ProjectArchive.Read(output));

		await Assert.That(failure.Message).IsEqualTo("The tenant archive theme night names a canvas script that is not in the archive.");
	}

	[Test]
	public async Task A_tenant_file_with_an_unknown_member_names_the_member()
	{
		var output = WriteWithTenant(out _);
		var path = Path.Combine(output, "tenant", "tenant.json");
		var tenant = JsonNode.Parse(File.ReadAllText(path))!;
		tenant["userSettings"] = new JsonObject();
		File.WriteAllText(path, tenant.ToJsonString());

		var failure = Assert.Throws<ArchiveException>(() => ProjectArchive.Read(output));

		await Assert.That(failure.Message).IsEqualTo("Invalid project archive: tenant/tenant.json.userSettings: unrecognized member.");
	}

	[Test]
	public async Task A_blur_value_that_is_out_of_range_is_an_archive_error()
	{
		var output = WriteWithTenant(out _);
		var path = Path.Combine(output, "tenant", "tenant.json");
		var tenant = JsonNode.Parse(File.ReadAllText(path))!;
		tenant["themes"]![0]!["backgroundBlurPx"] = 5000000000;
		File.WriteAllText(path, tenant.ToJsonString());

		var failure = Assert.Throws<ArchiveException>(() => ProjectArchive.Read(output));

		await Assert.That(failure.Message).IsEqualTo("Invalid project archive: tenant/tenant.json.themes[0].backgroundBlurPx: expected a non-negative integer.");
	}

	[Test]
	public async Task The_tenant_member_is_optional_in_version_3()
	{
		var output = WriteWithTenant(out _);
		var path = Path.Combine(output, "manifest.json");
		var manifest = JsonNode.Parse(File.ReadAllText(path))!;
		manifest.AsObject().Remove("tenant");
		File.WriteAllText(path, manifest.ToJsonString());

		var withoutTenant = ProjectArchive.Read(output);

		await Assert.That(withoutTenant.Tenant).IsNull();
		await Assert.That(withoutTenant.Manifest.Version).IsEqualTo(3);
	}

	private static (string Output, string Path, JsonNode Tenant) Tampered()
	{
		var output = WriteWithTenant(out _);
		var path = Path.Combine(output, "tenant", "tenant.json");
		return (output, path, JsonNode.Parse(File.ReadAllText(path))!);
	}

	[Test]
	public async Task Duplicate_member_names_in_the_tenant_file_are_an_archive_error()
	{
		var (output, path, _) = Tampered();
		File.WriteAllText(path, File.ReadAllText(path).Replace("\"themes\"", "\"themes\": [], \"themes\"", StringComparison.Ordinal));

		var failure = Assert.Throws<ArchiveException>(() => ProjectArchive.Read(output));

		await Assert.That(failure.Message).StartsWith("Invalid tenant archive: tenant/tenant.json:");
	}

	[Test]
	public async Task A_term_with_a_wrong_content_hash_is_refused()
	{
		var (output, path, tenant) = Tampered();
		tenant["chains"]!["contextTerms"]![0]!["head"]!["contentHash"] = new string('b', 64);
		File.WriteAllText(path, tenant.ToJsonString());

		var failure = Assert.Throws<ArchiveException>(() => ProjectArchive.Read(output));

		await Assert.That(failure.Message).IsEqualTo("Invalid tenant archive: Archive content hash mismatch: TERM_SHARED.");
	}

	[Test]
	public async Task Project_groups_with_duplicate_names_duplicate_project_ids_or_unknown_color_are_refused()
	{
		var (output1, path1, duplicateName) = Tampered();
		duplicateName["projectGroups"]![1]!["name"] = "shipyard";
		File.WriteAllText(path1, duplicateName.ToJsonString());
		await Assert.That(Assert.Throws<ArchiveException>(() => ProjectArchive.Read(output1)).Message)
			.IsEqualTo("Duplicate tenant archive project group name.");

		var (output2, path2, duplicateProject) = Tampered();
		duplicateProject["projectGroups"]![1]!["projectIds"] = new JsonArray(TenantFixture.GroupProjectIdA);
		File.WriteAllText(path2, duplicateProject.ToJsonString());
		await Assert.That(Assert.Throws<ArchiveException>(() => ProjectArchive.Read(output2)).Message)
			.IsEqualTo("The tenant archive assigns a project to more than one project group.");

		var (output3, path3, badColor) = Tampered();
		badColor["projectGroups"]![0]!["color"] = "neon-pink";
		File.WriteAllText(path3, badColor.ToJsonString());
		await Assert.That(Assert.Throws<ArchiveException>(() => ProjectArchive.Read(output3)).Message)
			.IsEqualTo("Invalid project archive: tenant/tenant.json.projectGroups[0].color: unknown value.");
	}

	[Test]
	public async Task A_term_with_no_history_steps_is_accepted_because_older_versions_are_only_not_available()
	{
		var (output, path, tenant) = Tampered();
		tenant["chains"]!["contextTerms"]![0]!["deltas"] = new JsonArray();
		File.WriteAllText(path, tenant.ToJsonString());

		var archive = ProjectArchive.Read(output);

		await Assert.That(archive.Tenant!.ContextTerms.Single().Deltas.Count).IsEqualTo(0);
	}

	[Test]
	public async Task An_image_type_outside_the_allow_list_or_a_file_extension_that_does_not_match_is_refused()
	{
		var (output, path, tenant) = Tampered();
		tenant["backgroundImages"]![0]!["contentType"] = "text/html";
		File.WriteAllText(path, tenant.ToJsonString());
		var type = Assert.Throws<ArchiveException>(() => ProjectArchive.Read(output));
		tenant["backgroundImages"]![0]!["contentType"] = "image/jpeg";
		File.WriteAllText(path, tenant.ToJsonString());
		var extension = Assert.Throws<ArchiveException>(() => ProjectArchive.Read(output));

		await Assert.That(type.Message).IsEqualTo("Unsupported background image type: text/html.");
		await Assert.That(extension.Message).StartsWith("The background image file tenant/backgrounds/");
	}

	[Test]
	public async Task An_unsupported_image_type_on_write_fails_and_leaves_an_old_archive_unchanged()
	{
		var source = ProjectArchive.Read(ProjectArchiveFixture.Unpack());
		var output = Path.Combine(Directory.CreateTempSubdirectory("logbook-archive-keep-").FullName, "written");
		ProjectArchive.Write(source.Bundle, source.Manifest.ProjectId, output, Path.GetTempPath(), includeInstructions: false, force: false, tenant: Tenant());
		var before = File.ReadAllText(Path.Combine(output, "tenant", "tenant.json"));
		var bad = Tenant() with { BackgroundImages = [new ArchiveBackgroundImage(ImageId, "sky.svg", "image/svg+xml", Stamp, ImageBytes)] };

		var failure = Assert.Throws<ArchiveException>(() => ProjectArchive.Write(source.Bundle, source.Manifest.ProjectId, output, Path.GetTempPath(), includeInstructions: false, force: true, tenant: bad));

		await Assert.That(failure.Message).IsEqualTo("Unsupported background image type: image/svg+xml.");
		await Assert.That(File.ReadAllText(Path.Combine(output, "tenant", "tenant.json"))).IsEqualTo(before);
		await Assert.That(Directory.GetDirectories(Path.GetDirectoryName(output)!).Length).IsEqualTo(1);
	}

	[Test]
	[Arguments("tenant/../structure.json")]
	[Arguments("tenant/backgrounds/../../structure.json")]
	public async Task A_dot_dot_path_under_the_tenant_folder_is_refused(string file)
	{
		var (output, path, tenant) = Tampered();
		tenant["canvasScripts"]![0]!["file"] = file;
		File.WriteAllText(path, tenant.ToJsonString());

		var failure = Assert.Throws<ArchiveException>(() => ProjectArchive.Read(output));

		await Assert.That(failure.Message).IsEqualTo($"Invalid tenant archive path: {file}.");
	}

	[Test]
	public async Task A_missing_referenced_tenant_file_is_refused()
	{
		var (output, _, _) = Tampered();
		File.Delete(Directory.GetFiles(Path.Combine(output, "tenant", "canvasScripts")).Single());

		var failure = Assert.Throws<ArchiveException>(() => ProjectArchive.Read(output));

		await Assert.That(failure.Message).StartsWith("The archive file cannot be read: tenant/canvasScripts/");
	}

	[Test]
	public async Task Duplicate_ids_slugs_and_active_themes_are_refused_on_write()
	{
		var theme = Tenant().Themes[0];
		var script = Tenant().CanvasScripts[0];
		var second = theme with { Id = "5a1f0f55-3b0e-4a39-9d1a-7d2c1c1d0020" };

		var twoActive = Assert.Throws<ArchiveException>(() => TenantArchive.Files(Tenant() with { Themes = [theme, second with { Slug = "other" }] }));
		var sameSlug = Assert.Throws<ArchiveException>(() => TenantArchive.Files(Tenant() with { Themes = [theme, second with { IsActive = false }] }));
		var sameId = Assert.Throws<ArchiveException>(() => TenantArchive.Files(Tenant() with { CanvasScripts = [script, script with { Slug = "other" }] }));

		await Assert.That(twoActive.Message).IsEqualTo("The tenant archive has more than one active theme.");
		await Assert.That(sameSlug.Message).IsEqualTo("Duplicate tenant archive slug.");
		await Assert.That(sameId.Message).IsEqualTo("Duplicate tenant archive record ID.");
	}

	private static void Save(string path, JsonNode tenant) => File.WriteAllText(path, tenant.ToJsonString());

	private static string ReadFailure(string output) => Assert.Throws<ArchiveException>(() => ProjectArchive.Read(output)).Message;

	[Test]
	public async Task A_lone_surrogate_escape_in_the_tenant_file_or_the_manifest_is_an_archive_error()
	{
		var (output, path, _) = Tampered();
		var manifestPath = Path.Combine(output, "manifest.json");
		var manifest = File.ReadAllText(manifestPath);
		File.WriteAllText(path, File.ReadAllText(path).Replace("\"Night\"", "\"\\ud800\"", StringComparison.Ordinal));
		var tenantFailure = ReadFailure(output);
		File.WriteAllText(path, File.ReadAllText(path).Replace("\"\\ud800\"", "\"Night\"", StringComparison.Ordinal));
		File.WriteAllText(manifestPath, manifest.Replace("\"agent-logbook-project\"", "\"\\udc00\"", StringComparison.Ordinal));
		var manifestFailure = ReadFailure(output);

		await Assert.That(tenantFailure).StartsWith("Invalid tenant archive: tenant/tenant.json:");
		await Assert.That(manifestFailure).StartsWith("Invalid project archive: manifest.json:");
	}

	[Test]
	public async Task Two_scripts_that_share_one_existing_file_are_refused()
	{
		var (output, path, tenant) = Tampered();
		var copy = tenant["canvasScripts"]![0]!.DeepClone();
		copy["id"] = "5a1f0f55-3b0e-4a39-9d1a-7d2c1c1d0030";
		copy["slug"] = "waves-two";
		tenant["canvasScripts"]!.AsArray().Add(copy);
		Save(path, tenant);

		await Assert.That(ReadFailure(output)).IsEqualTo("Two tenant archive records share one file.");
	}

	[Test]
	public async Task Two_images_that_share_one_existing_file_are_refused()
	{
		var (output, path, tenant) = Tampered();
		var copy = tenant["backgroundImages"]![0]!.DeepClone();
		copy["id"] = "5a1f0f55-3b0e-4a39-9d1a-7d2c1c1d0031";
		tenant["backgroundImages"]!.AsArray().Add(copy);
		Save(path, tenant);

		await Assert.That(ReadFailure(output)).IsEqualTo("Two tenant archive records share one file.");
	}

	[Test]
	public async Task A_term_of_another_context_and_a_context_with_a_scope_are_refused()
	{
		var (output, path, tenant) = Tampered();
		tenant["chains"]!["contextTerms"]![0]!["head"]!["contextKey"] = "default:other";
		Save(path, tenant);
		var term = ReadFailure(output);
		tenant["chains"]!["contextTerms"]![0]!["head"]!["contextKey"] = "shared";
		tenant["chains"]!["contexts"]![0]!["head"]!["scopeEntityId"] = "5a1f0f55-3b0e-4a39-9d1a-7d2c1c1d0040";
		Save(path, tenant);
		var scope = ReadFailure(output);

		await Assert.That(term).IsEqualTo("The tenant archive has a context term that is not tenant-level.");
		await Assert.That(scope).IsEqualTo("The tenant archive has a context term that is not tenant-level.");
	}

	[Test]
	public async Task A_theme_that_names_a_missing_background_image_is_refused()
	{
		var (output, path, tenant) = Tampered();
		tenant["themes"]![0]!["backgroundImageId"] = "5a1f0f55-3b0e-4a39-9d1a-7d2c1c1d0099";
		Save(path, tenant);

		await Assert.That(ReadFailure(output)).IsEqualTo("The tenant archive theme night names a background image that is not in the archive.");
	}

	[Test]
	public async Task Duplicate_ids_duplicate_slugs_and_two_active_themes_are_refused_on_read()
	{
		var (output, path, tenant) = Tampered();
		JsonNode Second(string id, string slug, bool active)
		{
			var copy = tenant["themes"]![0]!.DeepClone();
			copy["id"] = id;
			copy["slug"] = slug;
			copy["isActive"] = active;
			return copy;
		}

		var themes = tenant["themes"]!.AsArray();
		themes.Add(Second(ThemeId, "other", false));
		Save(path, tenant);
		var sameId = ReadFailure(output);
		themes.RemoveAt(1);
		themes.Add(Second("5a1f0f55-3b0e-4a39-9d1a-7d2c1c1d0050", "night", false));
		Save(path, tenant);
		var sameSlug = ReadFailure(output);
		themes.RemoveAt(1);
		themes.Add(Second("5a1f0f55-3b0e-4a39-9d1a-7d2c1c1d0050", "other", true));
		Save(path, tenant);
		var twoActive = ReadFailure(output);

		await Assert.That(sameId).IsEqualTo("Duplicate tenant archive record ID.");
		await Assert.That(sameSlug).IsEqualTo("Duplicate tenant archive slug.");
		await Assert.That(twoActive).IsEqualTo("The tenant archive has more than one active theme.");
	}

	[Test]
	public async Task The_tenant_output_is_stable_for_the_same_content()
	{
		var first = WriteWithTenant(out _);
		var second = WriteWithTenant(out _);

		await Assert.That(File.ReadAllText(Path.Combine(first, "tenant", "tenant.json"))).IsEqualTo(File.ReadAllText(Path.Combine(second, "tenant", "tenant.json")));
		await Assert.That(Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(first, "tenant", "tenant.json"))).EndsWith('\n')).IsTrue();
	}
}
