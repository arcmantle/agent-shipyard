using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentLogbook.Contract.Tests;

/// <summary>
/// The Parity corpus against the .NET implementation: the candidate CLI, its MCP server, and the Local API host in the build output,
/// compared with the golden files recorded from the TypeScript implementation. The Bun differ owns the comparison and applies the intended-difference rules.
/// </summary>
public partial class ParityTests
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

	private static IReadOnlyList<string> RuleIds()
	{
		using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(ContractPaths.Contract, "intended-differences.json")));
		return [.. document.RootElement.EnumerateArray().Select(rule => rule.GetProperty("id").GetString()!)];
	}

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
	/// One test for the whole corpus, so that the unused-rule report is complete: the differ reports an unused rule only when every case runs.
	/// It names every case that differs, and every intended-difference rule that changed no case.
	/// The cases are shared among workers. Each worker has its own host and database and runs its cases one after the other, each on empty tables, so the comparison of a case does not change.
	/// </summary>
	[Test]
	[ParityGate]
	public async Task The_candidate_matches_every_golden_file_and_every_intended_difference_is_used()
	{
		var caseIds = CaseIds();
		var workers = Math.Min(ParityGateAttribute.Workers, caseIds.Count);
		var failures = new System.Collections.Concurrent.ConcurrentBag<(string CaseId, string Message)>();
		var used = new System.Collections.Concurrent.ConcurrentBag<string>();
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

				foreach (var rule in UsedRules(result.Output))
				{
					used.Add(rule);
				}
			}
		}));

		var usedRules = used.ToHashSet(StringComparer.Ordinal);
		var messages = failures.OrderBy(failure => failure.CaseId, StringComparer.Ordinal).Select(failure => failure.Message).ToList();
		messages.AddRange(RuleIds().Where(rule => !usedRules.Contains(rule)).Select(rule => $"intended difference {rule} changed no case"));

		await Assert.That(messages).IsEmpty().Because(string.Join(Environment.NewLine, messages));
	}

	/// <summary>The rule ids from the report line <c>intended differences used: rule (case, case); rule (case)</c>.</summary>
	private static IEnumerable<string> UsedRules(string output)
	{
		var line = UsedRulesLine().Match(output);
		if (!line.Success || line.Groups[1].Value == "none")
		{
			yield break;
		}

		foreach (var entry in line.Groups[1].Value.Split("; "))
		{
			yield return entry[..entry.IndexOf(" (", StringComparison.Ordinal)];
		}
	}

	[GeneratedRegex(@"^intended differences used: (.*)$", RegexOptions.Multiline)]
	private static partial Regex UsedRulesLine();
}
