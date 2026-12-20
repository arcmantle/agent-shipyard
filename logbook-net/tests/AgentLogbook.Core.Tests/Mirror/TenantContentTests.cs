using System.Text;
using System.Text.Json;
using AgentLogbook.Core.Mirror;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.Synchronize;
using AgentLogbook.Testing;

namespace AgentLogbook.Core.Tests.Mirror;

/// <summary>The tenant-level data of the Git mirror: what is selected, and how it is redacted (Option A: the record model, with the patches built again).</summary>
public class TenantContentTests
{
	private const string Secret = TenantFixture.Secret;
	private const string Older = TenantFixture.OlderSecret;
	private const string Placeholder = "[REDACTED:github-token]";

	private static string Json(TenantArchiveContent tenant) => JsonSerializer.Serialize(tenant, RpcWire.JsonOptions);

	/// <summary>Every file of the mirror section: its path and its text (an image has no text).</summary>
	private static string Everything(TenantArchiveContent tenant) =>
		string.Join('\n', TenantArchive.Files(tenant, mirror: true).Select(file => file.Path + "\n" + (file.Path.EndsWith(".png", StringComparison.Ordinal) ? string.Empty : Encoding.UTF8.GetString(file.Content))));

	/// <summary>The text of every reverse patch of every chain. A reverse patch is base64, so a secret in an older revision is not visible in the JSON text.</summary>
	private static string Patches(TenantArchiveContent tenant) =>
		string.Join('\n', tenant.Contexts.SelectMany(chain => chain.Deltas).Concat(tenant.ContextTerms.SelectMany(chain => chain.Deltas)).Select(delta => Encoding.UTF8.GetString(delta.ReversePatch)));

	/// <summary>Each place that can hold a secret, one at a time, in the otherwise clean content.</summary>
	public static IEnumerable<(string Place, Func<TenantArchiveContent, TenantArchiveContent> Plant)> Places()
	{
		var clean = TenantFixture.Clean();
		var theme = clean.Themes[0];
		var script = clean.CanvasScripts[0];
		yield return ("theme name", tenant => tenant with { Themes = [theme with { Name = $"Night {Secret}" }] });
		yield return ("theme slug", tenant => tenant with { Themes = [theme with { Slug = $"night-{Secret}" }] });
		yield return ("theme token value", tenant => tenant with { Themes = [theme with { TokensJson = $$"""{"--accent":"{{Secret}}"}""" }] });
		yield return ("theme token key", tenant => tenant with { Themes = [theme with { TokensJson = $$"""{"{{Secret}}":"#112233"}""" }] });
		yield return ("theme canvas script parameters", tenant => tenant with { Themes = [theme with { CanvasScriptParamsJson = $$"""{"token":"{{Secret}}"}""" }] });
		yield return ("script name", tenant => tenant with { CanvasScripts = [script with { Name = $"Waves {Secret}" }] });
		yield return ("script slug", tenant => tenant with { CanvasScripts = [script with { Slug = $"waves-{Secret}" }] });
		yield return ("script description", tenant => tenant with { CanvasScripts = [script with { Description = $"A script {Secret}." }] });
		yield return ("script source", tenant => tenant with { CanvasScripts = [script with { SourceTs = $"const key = '{Secret}';\n" }] });
		yield return ("image file name", tenant => tenant with { BackgroundImages = [tenant.BackgroundImages[0] with { FileName = $"sky-{Secret}.png" }] });
		yield return ("context title", tenant => tenant with { Contexts = [TenantFixture.Context($"Shared {Secret}", "Shared terms.")] });
		yield return ("context summary", tenant => tenant with { Contexts = [TenantFixture.Context("Shared glossary", $"Terms {Secret}.")] });
		yield return ("context older revision", tenant => tenant with { Contexts = [TenantFixture.Context("Shared glossary", "Shared terms.", $"Older {Secret}", "Older terms.")] });
		yield return ("term", tenant => tenant with { ContextTerms = [TenantFixture.Term($"Mirror {Secret}", "A copy in git.")] });
		yield return ("term definition", tenant => tenant with { ContextTerms = [TenantFixture.Term("Mirror", $"A copy {Secret}.")] });
		yield return ("term older revision", tenant => tenant with { ContextTerms = [TenantFixture.Term("Mirror", "A copy in git.", $"An older copy {Secret}.")] });
		yield return ("user display name", tenant => tenant with { Users = [tenant.Users[0] with { DisplayName = $"User {Secret}" }] });
		yield return ("project group name", tenant => tenant with { ProjectGroups = [tenant.ProjectGroups[0] with { Name = $"Shipyard {Secret}" }] });
		yield return ("project group description", tenant => tenant with { ProjectGroups = [tenant.ProjectGroups[0] with { Description = $"Umbrella {Secret}." }] });
	}

	[Test]
	[MethodDataSource(nameof(Places))]
	public async Task A_secret_in_any_place_of_the_tenant_section_is_replaced_in_the_model_the_files_and_the_file_names(string place, Func<TenantArchiveContent, TenantArchiveContent> plant)
	{
		var planted = plant(TenantFixture.Clean());
		await Assert.That(Json(planted) + Patches(planted)).Contains(Secret);

		var result = MirrorRedaction.RedactTenant(planted);

		// The files are made from the redacted model, and the chain check of the tenant section accepts them (patches built again).
		var everything = Everything(result.Tenant);
		await Assert.That((Json(result.Tenant) + Patches(result.Tenant)).Contains(Secret[4..], StringComparison.Ordinal)).IsFalse().Because(place);
		await Assert.That(everything.Contains(Secret[4..], StringComparison.Ordinal)).IsFalse().Because(place);
		await Assert.That(everything + Patches(result.Tenant)).Contains(Placeholder);
		await Assert.That(result.Findings.Count).IsGreaterThan(0);
		await Assert.That(result.Findings.All(finding => finding.DetectorName == "github-token" && !finding.FileName.Contains(Secret, StringComparison.Ordinal))).IsTrue();
		// The result is also readable as a tenant section: write it, read it, compare.
		var folder = Directory.CreateTempSubdirectory("logbook-tenant-redact-").FullName;
		try
		{
			foreach (var (path, content) in TenantArchive.Files(result.Tenant, mirror: true))
			{
				Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(folder, path))!);
				File.WriteAllBytes(Path.Combine(folder, path), content);
			}

			await Assert.That(Json(ProjectArchive.ReadTenantFolder(Path.Combine(folder, "tenant")))).IsEqualTo(Json(result.Tenant));
		}
		finally
		{
			Directory.Delete(folder, recursive: true);
		}
	}

	[Test]
	public async Task A_secret_in_every_place_gives_one_clean_section_and_the_older_revisions_keep_their_shape()
	{
		var result = MirrorRedaction.RedactTenant(TenantFixture.WithSecrets());

		var everything = Everything(result.Tenant);
		await Assert.That(everything.Contains(Secret[4..], StringComparison.Ordinal)).IsFalse();
		await Assert.That(everything.Contains(Older[4..], StringComparison.Ordinal)).IsFalse();
		await Assert.That(Patches(TenantFixture.WithSecrets()).Contains(Older[4..], StringComparison.Ordinal)).IsTrue();
		await Assert.That((Json(result.Tenant) + Patches(result.Tenant)).Contains(Older[4..], StringComparison.Ordinal)).IsFalse();
		await Assert.That((Json(result.Tenant) + Patches(result.Tenant)).Contains(Secret[4..], StringComparison.Ordinal)).IsFalse();
		// Every revision of the context and of the term was redacted: the head and the older state have the same text, so their reverse patch is empty of text.
		await Assert.That(result.Tenant.Contexts.Single().Deltas.Count).IsEqualTo(2);
		await Assert.That(result.Tenant.Contexts.Single().Head.Title).IsEqualTo($"Shared {Placeholder}");
		await Assert.That(result.Tenant.ContextTerms.Single().Head.Definition).IsEqualTo($"A copy {Placeholder}.");
		await Assert.That(result.Tenant.Contexts.Single().Head.ContentHash).IsNotEqualTo(TenantFixture.WithSecrets().Contexts.Single().Head.ContentHash);
		await Assert.That(result.Tenant.Themes.Single().TokensJson).Contains("\"note [REDACTED:github-token]\":\"value [REDACTED:github-token]\"");
		await Assert.That(result.Tenant.Themes.Single().Id).IsEqualTo(TenantFixture.ThemeId);
		await Assert.That(result.Tenant.BackgroundImages.Single().Data).IsEquivalentTo(TenantFixture.ImageBytes);
	}

	[Test]
	public async Task A_section_with_no_secret_is_returned_as_it_is()
	{
		var tenant = TenantFixture.Clean();

		var result = MirrorRedaction.RedactTenant(tenant);

		await Assert.That(ReferenceEquals(result.Tenant, tenant)).IsTrue();
		await Assert.That(result.Findings).IsEmpty();
	}

	[Test]
	public async Task Two_slugs_that_are_equal_after_redaction_get_a_number_and_stay_unique()
	{
		var tenant = TenantFixture.Clean();
		var first = tenant.CanvasScripts[0] with { Slug = $"a-{Secret}" };
		var second = first with { Id = "5a1f0f55-3b0e-4a39-9d1a-7d2c1c1d0099", Slug = $"a-{Older}", Name = "Other" };

		var result = MirrorRedaction.RedactTenant(tenant with { CanvasScripts = [first, second] });

		await Assert.That(result.Tenant.CanvasScripts.Select(script => script.Slug).Order(StringComparer.Ordinal)).IsEquivalentTo(["a-[REDACTED:github-token]", "a-[REDACTED:github-token]~2"]);
		await Assert.That(Everything(result.Tenant).Contains("ghp_", StringComparison.Ordinal)).IsFalse();
	}

	[Test]
	public async Task Two_project_group_names_that_are_equal_after_redaction_get_a_number_and_stay_unique()
	{
		var tenant = TenantFixture.Clean();
		var first = tenant.ProjectGroups[0] with { Name = $"Group {Secret}", ProjectIds = [TenantFixture.GroupProjectIdA] };
		var second = first with { Id = "5a1f0f55-3b0e-4a39-9d1a-7d2c1c1d0098", Name = $"group {Older}", ProjectIds = [TenantFixture.GroupProjectIdB] };

		var result = MirrorRedaction.RedactTenant(tenant with { ProjectGroups = [first, second] });

		await Assert.That(result.Tenant.ProjectGroups.Select(group => group.Name).Order(StringComparer.Ordinal)).IsEquivalentTo(["Group [REDACTED:github-token]", "group [REDACTED:github-token]~2"]);
		await Assert.That(Everything(result.Tenant).Contains("ghp_", StringComparison.Ordinal)).IsFalse();
	}

	[Test]
	public async Task The_section_files_are_the_same_bytes_for_the_same_data_in_any_order_with_no_time_of_the_export()
	{
		var content = TenantFixture.WithSecrets();
		var shuffled = content with
		{
			Themes = [.. content.Themes.Reverse()],
			Users = [.. content.Users.Reverse()],
			ProjectGroups = [.. content.ProjectGroups.Select(group => group with { ProjectIds = [.. group.ProjectIds.Reverse()] }).Reverse()],
		};

		var first = TenantArchive.Files(MirrorRedaction.RedactTenant(content).Tenant, mirror: true);
		var second = TenantArchive.Files(MirrorRedaction.RedactTenant(shuffled).Tenant, mirror: true);

		await Assert.That(first.Select(file => file.Path)).IsEquivalentTo(second.Select(file => file.Path));
		await Assert.That(first.Zip(second).All(pair => pair.First.Content.SequenceEqual(pair.Second.Content))).IsTrue();
		await Assert.That(first.Select(file => file.Path).SequenceEqual(first.Select(file => file.Path).Order(StringComparer.Ordinal))).IsTrue();
	}

	[Test]
	public async Task The_selection_takes_the_tenant_level_contexts_terms_and_their_authors_only()
	{
		var shared = TenantFixture.Context("Shared glossary", "Shared terms.");
		var sharedTerm = TenantFixture.Term("Mirror", "A copy in git.");
		var projectContext = new CanonicalContextChain(
			shared.Head with { Id = "5a1f0f55-3b0e-4a39-9d1a-7d2c1c1d0040", Reference = "CTX_PROJECT", Key = "project", ScopeEntityId = "5a1f0f55-3b0e-4a39-9d1a-7d2c1c1d0041", CreatedBy = "5a1f0f55-3b0e-4a39-9d1a-7d2c1c1d0042", UpdatedBy = "5a1f0f55-3b0e-4a39-9d1a-7d2c1c1d0042" },
			shared.Deltas.Select(delta => delta with { Author = "5a1f0f55-3b0e-4a39-9d1a-7d2c1c1d0042" }).ToList());
		var projectTerm = new CanonicalContextTermChain(
			sharedTerm.Head with { Id = "5a1f0f55-3b0e-4a39-9d1a-7d2c1c1d0043", Reference = "TERM_PROJECT", ContextKey = "project", CreatedBy = "5a1f0f55-3b0e-4a39-9d1a-7d2c1c1d0042", UpdatedBy = "5a1f0f55-3b0e-4a39-9d1a-7d2c1c1d0042" },
			sharedTerm.Deltas.Select(delta => delta with { Author = "5a1f0f55-3b0e-4a39-9d1a-7d2c1c1d0042" }).ToList());
		var chains = new CanonicalChainBundle(
			[],
			[projectContext, shared],
			[projectTerm, sharedTerm],
			[],
			[],
			null,
			[new UserDirectoryRecord(TenantFixture.UserId, "subject-1", "A user", TenantFixture.Stamp), new UserDirectoryRecord("5a1f0f55-3b0e-4a39-9d1a-7d2c1c1d0042", "subject-2", "Another", TenantFixture.Stamp)]);
		var clean = TenantFixture.Clean();

		var tenant = TenantContent.Select(chains, new TenantThemeRows(clean.Themes, clean.CanvasScripts, clean.BackgroundImages), clean.ProjectGroups);

		await Assert.That(tenant.Contexts.Select(chain => chain.Head.Key)).IsEquivalentTo(["shared"]);
		await Assert.That(tenant.ContextTerms.Select(chain => chain.Head.Term)).IsEquivalentTo(["Mirror"]);
		await Assert.That(tenant.Users.Select(user => user.Id)).IsEquivalentTo([TenantFixture.UserId]);
		await Assert.That(Json(tenant)).IsEqualTo(Json(clean));
		await Assert.That(TenantContent.ThemeOwnerId("default", "alice")).IsEqualTo("default:alice");
	}
	private const int ImageLimit = 5 * 1024 * 1024;
	private const int ScriptLimit = 512 * 1024;

	private static TenantArchiveContent WithImage(int length) =>
		TenantFixture.Clean() with { BackgroundImages = [TenantFixture.Clean().BackgroundImages[0] with { Data = new byte[length] }] };

	private static TenantArchiveContent WithScript(string source) =>
		TenantFixture.Clean() with { CanvasScripts = [TenantFixture.Clean().CanvasScripts[0] with { SourceTs = source }] };

	[Test]
	[Arguments(1, true)]
	[Arguments(0, false)]
	[Arguments(ImageLimit, true)]
	[Arguments(ImageLimit + 1, false)]
	public async Task A_background_image_has_one_byte_to_five_MiB(int length, bool allowed)
	{
		var tenant = WithImage(length);

		if (allowed)
		{
			_ = TenantArchive.Files(tenant, mirror: true);
		}
		else
		{
			await Assert.That(() => TenantArchive.Files(tenant, mirror: true)).Throws<ArchiveException>();
		}
	}

	[Test]
	public async Task A_canvas_script_has_at_most_512_KiB_counted_in_UTF8_bytes()
	{
		var exact = new string('a', ScriptLimit);
		// Two-byte characters: 262144 of them are exactly 512 KiB, and the text has half as many characters as bytes.
		var multiByte = new string('\u00e9', ScriptLimit / 2);

		_ = TenantArchive.Files(WithScript(exact), mirror: true);
		_ = TenantArchive.Files(WithScript(multiByte), mirror: true);
		await Assert.That(() => TenantArchive.Files(WithScript(exact + "a"), mirror: true)).Throws<ArchiveException>();
		await Assert.That(() => TenantArchive.Files(WithScript(multiByte + "a"), mirror: true)).Throws<ArchiveException>();
		await Assert.That(() => TenantArchive.Files(WithScript(new string('\u00e9', (ScriptLimit / 2) + 1)), mirror: true)).Throws<ArchiveException>();
	}

	[Test]
	public async Task A_tenant_folder_with_an_image_and_a_script_at_the_limits_is_read_back()
	{
		var tenant = WithScript(new string('\u00e9', ScriptLimit / 2)) with { BackgroundImages = WithImage(ImageLimit).BackgroundImages };
		var root = Directory.CreateTempSubdirectory("logbook-limits-").FullName;
		try
		{
			foreach (var (path, bytes) in TenantArchive.Files(tenant, mirror: true))
			{
				Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(root, path))!);
				File.WriteAllBytes(Path.Combine(root, path), bytes);
			}

			var read = ProjectArchive.ReadTenantFolder(Path.Combine(root, "tenant"));

			await Assert.That(read.BackgroundImages.Single().Data.Length).IsEqualTo(ImageLimit);
			await Assert.That(read.CanvasScripts.Single().SourceTs.Length).IsEqualTo(ScriptLimit / 2);
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[Test]
	public async Task Project_group_custom_icons_round_trip_in_tenant_archive_and_enforce_size_hash_and_type()
	{
		var clean = TenantFixture.Clean();
		byte[] iconBytes = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x11, 0x22];
		var iconHash = AgentLogbook.Core.ProjectGroups.ProjectGroupContract.ComputeCustomIconHash(iconBytes);
		var withIcon = clean with
		{
			ProjectGroups = [clean.ProjectGroups[0] with { CustomIconHash = iconHash }],
			ProjectGroupCustomIcons = [new ArchiveProjectGroupCustomIcon(clean.ProjectGroups[0].Id, "image/png", iconHash, iconBytes)],
		};

		var files = TenantArchive.Files(withIcon, mirror: true);
		var iconFile = files.Single(file => file.Path.StartsWith("tenant/projectGroupIcons/", StringComparison.Ordinal));
		await Assert.That(iconFile.Path).EndsWith(".png");
		await Assert.That(iconFile.Content).IsEquivalentTo(iconBytes);

		var root = Directory.CreateTempSubdirectory("logbook-group-icon-").FullName;
		try
		{
			foreach (var (path, bytes) in files)
			{
				Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(root, path))!);
				File.WriteAllBytes(Path.Combine(root, path), bytes);
			}

			var read = ProjectArchive.ReadTenantFolder(Path.Combine(root, "tenant"));
			await Assert.That(read.ProjectGroups.Single().CustomIconHash).IsEqualTo(iconHash);
			await Assert.That(read.ProjectGroupCustomIcons.Single().ContentType).IsEqualTo("image/png");
			await Assert.That(read.ProjectGroupCustomIcons.Single().Hash).IsEqualTo(iconHash);
			await Assert.That(read.ProjectGroupCustomIcons.Single().Data).IsEquivalentTo(iconBytes);
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}

		// Oversized (> 1 MB), mismatched hash, and unsupported MIME type are rejected.
		var tooLargeBytes = new byte[AgentLogbook.Core.ProjectGroups.ProjectGroupContract.MaxCustomIconBytes + 1];
		var tooLargeHash = AgentLogbook.Core.ProjectGroups.ProjectGroupContract.ComputeCustomIconHash(tooLargeBytes);
		var tooLarge = clean with
		{
			ProjectGroups = [clean.ProjectGroups[0] with { CustomIconHash = tooLargeHash }],
			ProjectGroupCustomIcons = [new ArchiveProjectGroupCustomIcon(clean.ProjectGroups[0].Id, "image/png", tooLargeHash, tooLargeBytes)],
		};
		await Assert.That(() => TenantArchive.Files(tooLarge, mirror: true)).Throws<ArchiveException>();

		var badHash = clean with
		{
			ProjectGroups = [clean.ProjectGroups[0] with { CustomIconHash = new string('a', 64) }],
			ProjectGroupCustomIcons = [new ArchiveProjectGroupCustomIcon(clean.ProjectGroups[0].Id, "image/png", new string('a', 64), iconBytes)],
		};
		await Assert.That(() => TenantArchive.Files(badHash, mirror: true)).Throws<ArchiveException>();

		var badType = clean with
		{
			ProjectGroups = [clean.ProjectGroups[0] with { CustomIconHash = iconHash }],
			ProjectGroupCustomIcons = [new ArchiveProjectGroupCustomIcon(clean.ProjectGroups[0].Id, "image/svg+xml", iconHash, iconBytes)],
		};
		await Assert.That(() => TenantArchive.Files(badType, mirror: true)).Throws<ArchiveException>();
	}

	[Test]
	public async Task Nested_project_groups_round_trip_in_tenant_archive_and_reject_invalid_ancestry()
	{
		var clean = TenantFixture.Clean();
		var rootGroup = clean.ProjectGroups[0] with { ParentGroupId = null };
		var childGroup = rootGroup with
		{
			Id = "5a1f0f55-3b0e-4a39-9d1a-7d2c1c1d0091",
			Name = "Core Tools",
			ProjectIds = [],
			ParentGroupId = rootGroup.Id,
		};
		var grandchildGroup = rootGroup with
		{
			Id = "5a1f0f55-3b0e-4a39-9d1a-7d2c1c1d0092",
			Name = "Sandboxes",
			ProjectIds = [],
			ParentGroupId = childGroup.Id,
		};
		var nested = clean with { ProjectGroups = [grandchildGroup, childGroup, rootGroup] };

		var files = TenantArchive.Files(nested, mirror: true);
		var map = files.ToDictionary(file => file.Path, file => file.Content, StringComparer.Ordinal);
		var read = TenantArchive.Read(path => map[path]);
		await Assert.That(read.ProjectGroups.Single(group => group.Id == rootGroup.Id).ParentGroupId).IsNull();
		await Assert.That(read.ProjectGroups.Single(group => group.Id == childGroup.Id).ParentGroupId).IsEqualTo(rootGroup.Id);
		await Assert.That(read.ProjectGroups.Single(group => group.Id == grandchildGroup.Id).ParentGroupId).IsEqualTo(childGroup.Id);

		// Backward compatibility: older tenant.json omitting parentGroupId reads cleanly as null.
		var indexNode = System.Text.Json.Nodes.JsonNode.Parse(System.Text.Encoding.UTF8.GetString(map[TenantArchive.IndexFile]))!.AsObject();
		foreach (var item in indexNode["projectGroups"]!.AsArray())
		{
			item!.AsObject().Remove("parentGroupId");
		}

		map[TenantArchive.IndexFile] = System.Text.Encoding.UTF8.GetBytes(indexNode.ToJsonString());
		var legacyRead = TenantArchive.Read(path => map[path]);
		await Assert.That(legacyRead.ProjectGroups.All(group => group.ParentGroupId is null)).IsTrue();

		// Reject self-parent, missing parent, and cycles.
		var selfParent = clean with { ProjectGroups = [rootGroup with { ParentGroupId = rootGroup.Id }] };
		await Assert.That(() => TenantArchive.Files(selfParent, mirror: true)).Throws<ArchiveException>();

		var missingParent = clean with { ProjectGroups = [rootGroup with { ParentGroupId = "5a1f0f55-3b0e-4a39-9d1a-7d2c1c1d00ff" }] };
		await Assert.That(() => TenantArchive.Files(missingParent, mirror: true)).Throws<ArchiveException>();

		var cyclic = clean with
		{
			ProjectGroups =
			[
				rootGroup with { ParentGroupId = childGroup.Id },
				childGroup with { ParentGroupId = rootGroup.Id },
			],
		};
		await Assert.That(() => TenantArchive.Files(cyclic, mirror: true)).Throws<ArchiveException>();
	}
}
