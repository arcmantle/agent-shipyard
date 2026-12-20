using AgentLogbook.Core.ProjectGroups;

namespace AgentLogbook.Core.Tests.ProjectGroups;

public class ProjectGroupContractTests
{
	[Test]
	public async Task NormalizeName_trims_valid_names_and_rejects_blank_input()
	{
		await Assert.That(ProjectGroupContract.NormalizeName("  Shipyard  ")).IsEqualTo("Shipyard");
		await Assert.That(() => ProjectGroupContract.NormalizeName(null)).Throws<ProjectGroupException>();
		await Assert.That(() => ProjectGroupContract.NormalizeName("")).Throws<ProjectGroupException>();
		await Assert.That(() => ProjectGroupContract.NormalizeName("   \t\n ")).Throws<ProjectGroupException>();
	}

	[Test]
	public async Task NormalizeDescription_trims_text_and_turns_blank_input_into_null()
	{
		await Assert.That(ProjectGroupContract.NormalizeDescription("  Core tooling umbrella  ")).IsEqualTo("Core tooling umbrella");
		await Assert.That(ProjectGroupContract.NormalizeDescription(null)).IsNull();
		await Assert.That(ProjectGroupContract.NormalizeDescription("")).IsNull();
		await Assert.That(ProjectGroupContract.NormalizeDescription("   ")).IsNull();
	}

	[Test]
	public async Task NormalizeIcon_defaults_to_layers_accepts_curated_keys_and_rejects_unknown_keys()
	{
		await Assert.That(ProjectGroupContract.NormalizeIcon(null)).IsEqualTo("layers");
		await Assert.That(ProjectGroupContract.NormalizeIcon("  ANCHOR  ")).IsEqualTo("anchor");
		await Assert.That(ProjectGroupContract.NormalizeIcon("folder-kanban")).IsEqualTo("folder-kanban");
		await Assert.That(() => ProjectGroupContract.NormalizeIcon("")).Throws<ProjectGroupException>();
		await Assert.That(() => ProjectGroupContract.NormalizeIcon("   ")).Throws<ProjectGroupException>();
		await Assert.That(() => ProjectGroupContract.NormalizeIcon("not-a-lucide-icon")).Throws<ProjectGroupException>();
	}

	[Test]
	public async Task NormalizeColor_defaults_to_slate_accepts_curated_tokens_and_rejects_unknown_tokens()
	{
		await Assert.That(ProjectGroupContract.NormalizeColor(null)).IsEqualTo("slate");
		await Assert.That(ProjectGroupContract.NormalizeColor("  BLUE  ")).IsEqualTo("blue");
		await Assert.That(ProjectGroupContract.NormalizeColor("emerald")).IsEqualTo("emerald");
		await Assert.That(() => ProjectGroupContract.NormalizeColor("")).Throws<ProjectGroupException>();
		await Assert.That(() => ProjectGroupContract.NormalizeColor("   ")).Throws<ProjectGroupException>();
		await Assert.That(() => ProjectGroupContract.NormalizeColor("#ff00aa")).Throws<ProjectGroupException>();
		await Assert.That(() => ProjectGroupContract.NormalizeColor("neon-pink")).Throws<ProjectGroupException>();
	}

	[Test]
	public async Task ValidateCustomIcon_accepts_allowed_raster_types_up_to_1mb_and_computes_sha256_hash()
	{
		byte[] sampleBytes = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
		var expectedHash = ProjectGroupContract.ComputeCustomIconHash(sampleBytes);

		foreach (var (raw, expected) in new[]
		{
			("image/png", "image/png"),
			("  IMAGE/PNG; charset=binary ", "image/png"),
			("image/jpeg", "image/jpeg"),
			("image/webp", "image/webp"),
			("image/gif", "image/gif"),
			("image/avif", "image/avif"),
		})
		{
			var icon = ProjectGroupContract.ValidateCustomIcon(raw, sampleBytes);
			await Assert.That(icon.ContentType).IsEqualTo(expected);
			await Assert.That(icon.Bytes).IsEquivalentTo(sampleBytes);
			await Assert.That(icon.Hash).IsEqualTo(expectedHash);
			await Assert.That(icon.Hash.Length).IsEqualTo(64);
		}

		var exactMax = new byte[ProjectGroupContract.MaxCustomIconBytes];
		exactMax[0] = 1;
		var maxIcon = ProjectGroupContract.ValidateCustomIcon("image/png", exactMax);
		await Assert.That(maxIcon.Bytes.Length).IsEqualTo(ProjectGroupContract.MaxCustomIconBytes);
	}

	[Test]
	public async Task ValidateCustomIcon_rejects_svg_other_types_empty_data_and_oversized_files()
	{
		byte[] sampleBytes = [1, 2, 3, 4];

		await Assert.That(() => ProjectGroupContract.ValidateCustomIcon("image/svg+xml", sampleBytes)).Throws<ProjectGroupException>();
		await Assert.That(() => ProjectGroupContract.ValidateCustomIcon("text/plain", sampleBytes)).Throws<ProjectGroupException>();
		await Assert.That(() => ProjectGroupContract.ValidateCustomIcon(null, sampleBytes)).Throws<ProjectGroupException>();
		await Assert.That(() => ProjectGroupContract.ValidateCustomIcon("   ", sampleBytes)).Throws<ProjectGroupException>();
		await Assert.That(() => ProjectGroupContract.ValidateCustomIcon("image/png", null)).Throws<ProjectGroupException>();
		await Assert.That(() => ProjectGroupContract.ValidateCustomIcon("image/png", [])).Throws<ProjectGroupException>();
		await Assert.That(() => ProjectGroupContract.ValidateCustomIcon("image/png", new byte[ProjectGroupContract.MaxCustomIconBytes + 1])).Throws<ProjectGroupException>();
	}

	[Test]
	public async Task NormalizeParentGroupId_accepts_null_and_valid_uuids_and_rejects_blank_or_invalid_values()
	{
		await Assert.That(ProjectGroupContract.NormalizeParentGroupId(null)).IsNull();
		await Assert.That(ProjectGroupContract.NormalizeParentGroupId("  11111111-2222-4333-8444-555555555555  "))
			.IsEqualTo("11111111-2222-4333-8444-555555555555");
		await Assert.That(ProjectGroupContract.NormalizeParentGroupId("11111111-2222-4333-8444-555555555555".ToUpperInvariant()))
			.IsEqualTo("11111111-2222-4333-8444-555555555555");
		await Assert.That(() => ProjectGroupContract.NormalizeParentGroupId("")).Throws<ProjectGroupException>();
		await Assert.That(() => ProjectGroupContract.NormalizeParentGroupId("   ")).Throws<ProjectGroupException>();
		await Assert.That(() => ProjectGroupContract.NormalizeParentGroupId("not-a-uuid")).Throws<ProjectGroupException>();
	}
}
