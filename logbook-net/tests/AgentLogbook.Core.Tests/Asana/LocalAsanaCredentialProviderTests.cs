using AgentLogbook.Core.Asana;
using AgentLogbook.Core.ShipyardData;

namespace AgentLogbook.Core.Tests.Asana;

public class LocalAsanaCredentialProviderTests
{
	private static async Task WithFolder(Func<ShipyardLogbookFolder, Task> body)
	{
		var home = Directory.CreateTempSubdirectory("logbook-asana-cred-").FullName;
		try
		{
			var folder = ShipyardLogbookFolder.Resolve(name => name == ShipyardLogbookFolder.HomeVariable ? home : null, home);
			await body(folder);
		}
		finally
		{
			Directory.Delete(home, recursive: true);
		}
	}

	[Test]
	public Task Environment_variable_overrides_local_credential_file_when_both_are_present() => WithFolder(async folder =>
	{
		const string envToken = "pat-env-secret-123";
		const string fileToken = "pat-file-secret-456";
		var provider = new LocalAsanaCredentialProvider(
			folder,
			name => name == LocalAsanaCredentialProvider.EnvironmentVariableName ? envToken : null);

		await provider.SetLocalTokenAsync(fileToken);

		var resolved = await provider.GetAccessTokenAsync();
		var status = await provider.GetStatusAsync();

		await Assert.That(resolved).IsEqualTo(envToken);
		await Assert.That(status.Configured).IsTrue();
		await Assert.That(status.Source).IsEqualTo(AsanaCredentialSource.Environment);
		await Assert.That(status.EnvironmentConfigured).IsTrue();
		await Assert.That(status.LocalFileConfigured).IsTrue();
		await Assert.That(status.LocalFilePath).IsEqualTo(folder.AsanaCredentialsFile);
	});

	[Test]
	[Arguments(null)]
	[Arguments("")]
	[Arguments("   ")]
	public Task Falls_back_to_local_credential_file_when_environment_variable_is_unset_or_blank(string? envValue) => WithFolder(async folder =>
	{
		const string fileToken = "pat-local-fallback-789";
		var provider = new LocalAsanaCredentialProvider(
			folder,
			name => name == LocalAsanaCredentialProvider.EnvironmentVariableName ? envValue : null);

		await provider.SetLocalTokenAsync($"  {fileToken}\n");

		var resolved = await provider.GetAccessTokenAsync();
		var status = await provider.GetStatusAsync();

		await Assert.That(resolved).IsEqualTo(fileToken);
		await Assert.That(status.Configured).IsTrue();
		await Assert.That(status.Source).IsEqualTo(AsanaCredentialSource.LocalFile);
		await Assert.That(status.EnvironmentConfigured).IsFalse();
		await Assert.That(status.LocalFileConfigured).IsTrue();
		if (!OperatingSystem.IsWindows())
		{
			await Assert.That(File.GetUnixFileMode(folder.AsanaCredentialsFile))
				.IsEqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite);
		}
	});

	[Test]
	public Task Missing_token_fails_with_clear_actionable_error_and_unconfigured_status() => WithFolder(async folder =>
	{
		var provider = new LocalAsanaCredentialProvider(folder, _ => null);

		var status = await provider.GetStatusAsync();
		var exception = await Assert.ThrowsAsync<AsanaCredentialException>(() => provider.GetAccessTokenAsync());

		await Assert.That(status.Configured).IsFalse();
		await Assert.That(status.Source).IsEqualTo(AsanaCredentialSource.None);
		await Assert.That(status.EnvironmentConfigured).IsFalse();
		await Assert.That(status.LocalFileConfigured).IsFalse();
		await Assert.That(exception!.Message).Contains("ASANA_ACCESS_TOKEN").And.Contains("alog asana token set");
	});

	[Test]
	public Task Set_rejects_empty_or_control_character_tokens_without_echoing_secret_and_clear_is_idempotent() => WithFolder(async folder =>
	{
		const string secretWithNewline = "pat-secret\nline2";
		var provider = new LocalAsanaCredentialProvider(folder, _ => null);

		var emptyError = await Assert.ThrowsAsync<AsanaCredentialException>(() => provider.SetLocalTokenAsync("   "));
		var controlError = await Assert.ThrowsAsync<AsanaCredentialException>(() => provider.SetLocalTokenAsync(secretWithNewline));

		await Assert.That(emptyError!.Message).Contains("cannot be empty");
		await Assert.That(controlError!.Message).Contains("control characters").And.DoesNotContain("pat-secret");
		await Assert.That(File.Exists(folder.AsanaCredentialsFile)).IsFalse();
		await Assert.That(await provider.ClearLocalTokenAsync()).IsFalse();

		await provider.SetLocalTokenAsync("pat-to-clear");
		await Assert.That(File.Exists(folder.AsanaCredentialsFile)).IsTrue();
		await Assert.That(await provider.ClearLocalTokenAsync()).IsTrue();
		await Assert.That(File.Exists(folder.AsanaCredentialsFile)).IsFalse();
		await Assert.That(await provider.ClearLocalTokenAsync()).IsFalse();
	});

	[Test]
	public Task Malformed_local_credential_file_fails_clearly_and_does_not_block_environment_token() => WithFolder(async folder =>
	{
		folder.EnsureExists();
		await File.WriteAllTextAsync(folder.AsanaCredentialsFile, "{ not json");

		var fileOnly = new LocalAsanaCredentialProvider(folder, _ => null);
		var withEnv = new LocalAsanaCredentialProvider(
			folder,
			name => name == LocalAsanaCredentialProvider.EnvironmentVariableName ? "pat-env-wins" : null);

		var error = await Assert.ThrowsAsync<AsanaCredentialException>(() => fileOnly.GetAccessTokenAsync());

		await Assert.That(error!.Message).Contains("not valid JSON").And.Contains("alog asana token clear");
		await Assert.That(await File.ReadAllTextAsync(folder.AsanaCredentialsFile)).IsEqualTo("{ not json");
		await Assert.That(await withEnv.GetAccessTokenAsync()).IsEqualTo("pat-env-wins");
	});
}
