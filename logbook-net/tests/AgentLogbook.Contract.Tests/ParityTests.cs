using System.Text.Json;

namespace AgentLogbook.Contract.Tests;

/// <summary>
/// The Parity corpus against the .NET implementation: the candidate CLI, its MCP server, and the Local API host in the build output,
/// compared with its own golden files. The .NET tool owns the golden files: after a deliberate behavior change run <c>bun src/parity.ts check --update</c> in the same commit. The Bun differ owns the comparison.
/// </summary>
public class ParityTests
{
	/// <summary>The case ids of <c>contract/cases</c>.</summary>
	private static IReadOnlyList<string> CaseIds() =>
		[.. Directory.EnumerateFiles(Path.Combine(ContractPaths.Contract, "cases"), "*.case.json", SearchOption.AllDirectories)
			.Select(file =>
			{
				using var document = JsonDocument.Parse(File.ReadAllText(file));
				return document.RootElement.GetProperty("id").GetString()!;
			})
			.Order(StringComparer.Ordinal)];

	/// <summary>Runs the differ over one case on empty tables: the Local API host has one tenant, so cases must not see each other's records.</summary>
	private static async Task<BunTool.Result> CheckCaseAsync(string caseId, LocalApiHost host)
	{
		await host.EmptyTablesAsync();
		var cli = JsonSerializer.Serialize(new[] { LocalApiHost.DotnetHost, LocalApiHost.CliDll });
		return await BunTool.RunAsync(
			["src/parity.ts", "check", "--candidate-cli", cli, "--candidate-url", host.Url, caseId],
			new Dictionary<string, string>
			{
				["AGENT_LOGBOOK_API_URL"] = host.Url,
				// A site case installs the fixture instruction release in the database of this host. The variable of the environment of the run must not name another database.
				["AGENT_LOGBOOK_LOCAL_PG_URL"] = host.PostgresUrl,
			});
	}

	/// <summary>
	/// One test for the whole corpus. It names every case that differs from its golden file.
	/// The cases are shared among workers. Each worker has its own host and database and runs its cases one after the other, each on empty tables, so the comparison of a case does not change.
	/// </summary>
	[Test]
	[ParityGate]
	public async Task The_candidate_matches_every_golden_file()
	{
		var caseIds = CaseIds();
		var workers = Math.Min(ParityGateAttribute.Workers, caseIds.Count);
		var failures = new System.Collections.Concurrent.ConcurrentBag<(string CaseId, string Message)>();
		var next = -1;
		await Task.WhenAll(Enumerable.Range(0, workers).Select(async index =>
		{
			var host = await LocalApiHost.StartAsync(index);
			// A shared counter hands out the cases, so a slow case does not leave another worker idle.
			for (var at = Interlocked.Increment(ref next); at < caseIds.Count; at = Interlocked.Increment(ref next))
			{
				var caseId = caseIds[at];
				var result = await CheckCaseAsync(caseId, host);
				if (!result.Succeeded)
				{
					failures.Add((caseId, $"case {caseId} differs from its golden file:{Environment.NewLine}{result.Output}"));
					continue;
				}
			}
		}));

		var messages = failures.OrderBy(failure => failure.CaseId, StringComparer.Ordinal).Select(failure => failure.Message).ToList();

		await Assert.That(messages).IsEmpty().Because(string.Join(Environment.NewLine, messages));
	}
}
