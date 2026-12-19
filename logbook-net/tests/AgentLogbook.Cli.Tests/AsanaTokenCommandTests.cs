using System.Text.Json;
using AgentLogbook.Cli;
using AgentLogbook.Core.Asana;
using AgentLogbook.Core.ShipyardData;

namespace AgentLogbook.Cli.Tests;

public class AsanaTokenCommandTests
{
	private static async Task WithHome(Func<string, Task> body)
	{
		var home = Directory.CreateTempSubdirectory("logbook-asana-cli-").FullName;
		try
		{
			await body(home);
		}
		finally
		{
			Directory.Delete(home, recursive: true);
		}
	}

	private static async Task<(int Exit, string Out, string Err)> RunAsync(
		string home,
		string[] args,
		string? envToken = null,
		TextReader? stdin = null)
	{
		var stdout = new StringWriter();
		var stderr = new StringWriter();
		string? GetEnv(string name) => name switch
		{
			ShipyardLogbookFolder.HomeVariable => home,
			LocalAsanaCredentialProvider.EnvironmentVariableName => envToken,
			_ => null,
		};

		var exit = await CliApp.RunAsync(args, stdout, stderr, CancellationToken.None, home, GetEnv, stdin);
		return (exit, stdout.ToString(), stderr.ToString());
	}

	[Test]
	public Task Set_stores_token_in_local_file_and_status_reports_local_source_without_printing_secret() => WithHome(async home =>
	{
		const string secret = "2/1234567890/super-secret-asana-pat";
		var set = await RunAsync(home, ["asana", "token", "set", "--token", secret]);
		var setJson = await RunAsync(home, ["asana", "token", "set", "--token", secret, "--json"]);
		var status = await RunAsync(home, ["asana", "token", "status"]);
		var statusJson = await RunAsync(home, ["asana", "token", "status", "--json"]);

		await Assert.That(set.Exit).IsEqualTo(0);
		await Assert.That(set.Err).IsEmpty();
		await Assert.That(set.Out).Contains("Saved local Asana token").And.DoesNotContain(secret);

		await Assert.That(setJson.Exit).IsEqualTo(0);
		await Assert.That(setJson.Out).DoesNotContain(secret);
		using (var doc = JsonDocument.Parse(setJson.Out))
		{
			await Assert.That(doc.RootElement.GetProperty("command").GetString()).IsEqualTo("asana-token-set");
			await Assert.That(doc.RootElement.GetProperty("configured").GetBoolean()).IsTrue();
			await Assert.That(doc.RootElement.GetProperty("source").GetString()).IsEqualTo("localFile");
			await Assert.That(doc.RootElement.GetProperty("localFileConfigured").GetBoolean()).IsTrue();
			await Assert.That(doc.RootElement.GetProperty("environmentConfigured").GetBoolean()).IsFalse();
		}

		await Assert.That(status.Exit).IsEqualTo(0);
		await Assert.That(status.Out).Contains("configured (source: local file)").And.DoesNotContain(secret);

		await Assert.That(statusJson.Exit).IsEqualTo(0);
		await Assert.That(statusJson.Out).DoesNotContain(secret);
		using (var doc = JsonDocument.Parse(statusJson.Out))
		{
			await Assert.That(doc.RootElement.GetProperty("command").GetString()).IsEqualTo("asana-token-status");
			await Assert.That(doc.RootElement.GetProperty("source").GetString()).IsEqualTo("localFile");
		}

		var filePath = Path.Combine(home, "logbook", ShipyardLogbookFolder.AsanaCredentialsFileName);
		await Assert.That(File.Exists(filePath)).IsTrue();
	});

	[Test]
	public Task Set_with_stdin_stores_token_without_printing_secret() => WithHome(async home =>
	{
		const string secret = "2/stdin-secret-asana-pat";
		using var input = new StringReader($"  {secret}\n");
		var set = await RunAsync(home, ["asana", "token", "set", "--stdin"], stdin: input);

		await Assert.That(set.Exit).IsEqualTo(0);
		await Assert.That(set.Out + set.Err).DoesNotContain(secret);

		var folder = ShipyardLogbookFolder.Resolve(name => name == ShipyardLogbookFolder.HomeVariable ? home : null, home);
		var provider = new LocalAsanaCredentialProvider(folder, _ => null);
		await Assert.That(await provider.GetAccessTokenAsync()).IsEqualTo(secret);
	});

	[Test]
	public Task Status_reports_environment_precedence_over_local_file_and_unconfigured_state() => WithHome(async home =>
	{
		const string envSecret = "2/env-secret-pat";
		const string fileSecret = "2/file-secret-pat";

		var unconfigured = await RunAsync(home, ["asana", "token", "status"]);
		var unconfiguredJson = await RunAsync(home, ["asana", "token", "status", "--json"]);

		await Assert.That(unconfigured.Exit).IsEqualTo(0);
		await Assert.That(unconfigured.Out).Contains("not configured").And.Contains("ASANA_ACCESS_TOKEN").And.Contains("alog asana token set");
		using (var doc = JsonDocument.Parse(unconfiguredJson.Out))
		{
			await Assert.That(doc.RootElement.GetProperty("configured").GetBoolean()).IsFalse();
			await Assert.That(doc.RootElement.GetProperty("source").GetString()).IsEqualTo("none");
		}

		await RunAsync(home, ["asana", "token", "set", "--token", fileSecret]);
		var envOverride = await RunAsync(home, ["asana", "token", "status"], envToken: envSecret);
		var envOverrideJson = await RunAsync(home, ["asana", "token", "status", "--json"], envToken: envSecret);

		await Assert.That(envOverride.Exit).IsEqualTo(0);
		await Assert.That(envOverride.Out).Contains("configured (source: environment)").And.DoesNotContain(envSecret).And.DoesNotContain(fileSecret);
		await Assert.That(envOverrideJson.Out).DoesNotContain(envSecret).And.DoesNotContain(fileSecret);
		using (var doc = JsonDocument.Parse(envOverrideJson.Out))
		{
			await Assert.That(doc.RootElement.GetProperty("configured").GetBoolean()).IsTrue();
			await Assert.That(doc.RootElement.GetProperty("source").GetString()).IsEqualTo("environment");
			await Assert.That(doc.RootElement.GetProperty("environmentConfigured").GetBoolean()).IsTrue();
			await Assert.That(doc.RootElement.GetProperty("localFileConfigured").GetBoolean()).IsTrue();
		}
	});

	[Test]
	public Task Clear_removes_local_file_idempotently_and_notes_active_environment_token() => WithHome(async home =>
	{
		const string fileSecret = "2/file-to-clear";
		const string envSecret = "2/env-still-active";

		var before = await RunAsync(home, ["asana", "token", "clear", "--json"]);
		await Assert.That(before.Exit).IsEqualTo(0);
		using (var doc = JsonDocument.Parse(before.Out))
		{
			await Assert.That(doc.RootElement.GetProperty("command").GetString()).IsEqualTo("asana-token-clear");
			await Assert.That(doc.RootElement.GetProperty("cleared").GetBoolean()).IsFalse();
			await Assert.That(doc.RootElement.GetProperty("configured").GetBoolean()).IsFalse();
		}

		await RunAsync(home, ["asana", "token", "set", "--token", fileSecret]);
		var cleared = await RunAsync(home, ["asana", "token", "clear"], envToken: envSecret);
		var clearedJson = await RunAsync(home, ["asana", "token", "clear", "--json"], envToken: envSecret);

		await Assert.That(cleared.Exit).IsEqualTo(0);
		await Assert.That(cleared.Out).Contains("Cleared local Asana token").And.Contains("ASANA_ACCESS_TOKEN");
		await Assert.That(cleared.Out + cleared.Err).DoesNotContain(fileSecret).And.DoesNotContain(envSecret);
		await Assert.That(File.Exists(Path.Combine(home, "logbook", ShipyardLogbookFolder.AsanaCredentialsFileName))).IsFalse();

		await Assert.That(clearedJson.Exit).IsEqualTo(0);
		using (var doc = JsonDocument.Parse(clearedJson.Out))
		{
			await Assert.That(doc.RootElement.GetProperty("cleared").GetBoolean()).IsFalse();
			await Assert.That(doc.RootElement.GetProperty("configured").GetBoolean()).IsTrue();
			await Assert.That(doc.RootElement.GetProperty("source").GetString()).IsEqualTo("environment");
		}
	});

	[Test]
	public Task Invalid_set_inputs_and_malformed_file_fail_cleanly_without_leaking_secrets() => WithHome(async home =>
	{
		const string badSecret = "2/secret\nwith-newline";

		var missing = await RunAsync(home, ["asana", "token", "set"]);
		var both = await RunAsync(home, ["asana", "token", "set", "--token", "pat", "--stdin"]);
		var blank = await RunAsync(home, ["asana", "token", "set", "--token", "   "]);
		var control = await RunAsync(home, ["asana", "token", "set", "--token", badSecret]);
		var blankJson = await RunAsync(home, ["asana", "token", "set", "--token", "   ", "--json"]);

		await Assert.That(missing.Exit).IsEqualTo(1);
		await Assert.That(missing.Out).IsEmpty();
		await Assert.That(missing.Err).Contains("--token").And.Contains("--stdin");

		await Assert.That(both.Exit).IsEqualTo(1);
		await Assert.That(both.Err).Contains("either --token <token> or --stdin");

		await Assert.That(blank.Exit).IsEqualTo(1);
		await Assert.That(blank.Err).Contains("cannot be empty");

		await Assert.That(control.Exit).IsEqualTo(1);
		await Assert.That(control.Err).Contains("control characters").And.DoesNotContain("2/secret");

		await Assert.That(blankJson.Exit).IsEqualTo(1);
		await Assert.That(blankJson.Out).IsEmpty();
		using (var doc = JsonDocument.Parse(blankJson.Err))
		{
			await Assert.That(doc.RootElement.GetProperty("error").GetString()).Contains("cannot be empty");
		}

		Directory.CreateDirectory(Path.Combine(home, "logbook"));
		await File.WriteAllTextAsync(Path.Combine(home, "logbook", ShipyardLogbookFolder.AsanaCredentialsFileName), "{ bad json");
		var brokenStatus = await RunAsync(home, ["asana", "token", "status"]);
		await Assert.That(brokenStatus.Exit).IsEqualTo(1);
		await Assert.That(brokenStatus.Err).Contains("not valid JSON");
	});
}
