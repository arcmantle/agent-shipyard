using System.Text.Json;
using AgentLogbook.Core.ProjectSettings;

namespace AgentLogbook.Core.Tests.ProjectSettings;

public class ProjectSettingsContractTests
{
	[Test]
	public async Task Normalize_trims_asana_fields_clears_blank_optionals_and_requires_board_gid()
	{
		var normalized = ProjectSettingsContract.Normalize(new ProjectSettingsDocument
		{
			ExternalTrackers = new ProjectExternalTrackersSettings
			{
				Asana = new AsanaProjectSettings
				{
					WorkspaceGid = "  111  ",
					WorkspaceName = "  Engineering  ",
					BoardGid = " 222 ",
					BoardName = "  Roadmap  ",
					DefaultColumnGid = "   ",
					DefaultColumnName = null,
				},
			},
		});

		var asana = normalized.ExternalTrackers.Asana;
		await Assert.That(asana).IsNotNull();
		await Assert.That(asana!.WorkspaceGid).IsEqualTo("111");
		await Assert.That(asana.WorkspaceName).IsEqualTo("Engineering");
		await Assert.That(asana.BoardGid).IsEqualTo("222");
		await Assert.That(asana.BoardName).IsEqualTo("Roadmap");
		await Assert.That(asana.DefaultColumnGid).IsNull();
		await Assert.That(asana.DefaultColumnName).IsNull();

		var missingBoard = await Assert.ThrowsAsync<ProjectSettingsException>(() => Task.FromResult(
			ProjectSettingsContract.Normalize(new ProjectSettingsDocument
			{
				ExternalTrackers = new ProjectExternalTrackersSettings
				{
					Asana = new AsanaProjectSettings { BoardGid = "   " },
				},
			})));
		await Assert.That(missingBoard!.Message).Contains("boardGid");
	}

	[Test]
	public async Task RejectSecrets_rejects_secret_fields_at_any_depth_and_allows_non_secret_settings()
	{
		using var valid = JsonDocument.Parse(
			"""{"externalTrackers":{"asana":{"workspaceGid":"1","workspaceName":"Eng","boardGid":"2","boardName":"Board","defaultColumnGid":"3","defaultColumnName":"Todo"}}}""");
		ProjectSettingsContract.RejectSecrets(valid.RootElement);

		foreach (var payload in new[]
		{
			"""{"token":"secret"}""",
			"""{"externalTrackers":{"asana":{"boardGid":"2","personal_access_token":"1/abc"}}}""",
			"""{"externalTrackers":{"asana":{"boardGid":"2","apiKey":"k"}}}""",
		})
		{
			using var bad = JsonDocument.Parse(payload);
			var error = await Assert.ThrowsAsync<ProjectSettingsException>(() =>
			{
				ProjectSettingsContract.RejectSecrets(bad.RootElement);
				return Task.CompletedTask;
			});
			await Assert.That(error!.Message).Contains("secrets");
		}
	}

	[Test]
	public async Task NormalizeProvider_lowercases_and_rejects_blank_values()
	{
		await Assert.That(ProjectSettingsContract.NormalizeProvider("  Asana  ")).IsEqualTo("asana");

		var blank = await Assert.ThrowsAsync<ProjectSettingsException>(() => Task.FromResult(
			ProjectSettingsContract.NormalizeProvider("   ")));
		await Assert.That(blank!.Message).Contains("Provider");
	}
}
