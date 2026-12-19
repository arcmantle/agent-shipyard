using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Cli.FakeHost;
using AgentLogbook.Cli.Tests.Mcp;
using AgentLogbook.Core.Asana;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage;

namespace AgentLogbook.Cli.Tests.Serve;

/// <summary>
/// End-to-end CLI and MCP (classic + Code Mode) tests for Asana link, relink, show, and unlink over FakeLocalHost
/// with a stubbed Asana HTTP handler.
/// </summary>
public class AsanaLinkCommandTests
{
	private sealed class StubCredentialProvider(string? token) : IAsanaCredentialProvider
	{
		public Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default) =>
			token is not null
				? Task.FromResult(token)
				: Task.FromException<string>(new AsanaCredentialException("No Asana Personal Access Token is configured."));

		public Task<AsanaCredentialStatus> GetStatusAsync(CancellationToken cancellationToken = default) =>
			Task.FromResult(new AsanaCredentialStatus(
				token is not null,
				token is not null ? AsanaCredentialSource.Environment : AsanaCredentialSource.None,
				token is not null,
				false,
				"/tmp/asana-credentials.json"));
	}

	private sealed class RecordingAsanaHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
	{
		public List<(HttpMethod Method, Uri? Uri)> Requests { get; } = [];

		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			Requests.Add((request.Method, request.RequestUri));
			return Task.FromResult(respond(request));
		}
	}

	private static string NewWorkspace(string name)
	{
		var root = Path.Combine(Directory.CreateTempSubdirectory("logbook-cli-asana-").FullName, name);
		Directory.CreateDirectory(root);
		File.WriteAllText(Path.Combine(root, "pnpm-workspace.yaml"), "");
		return root;
	}

	private static (int Exit, string Out, string Err) Run(string workspace, Func<string, string?> environment, params string[] args)
	{
		var stdout = new StringWriter();
		var stderr = new StringWriter();
		var exit = CliApp.Run(args, stdout, stderr, workspace, environment);
		return (exit, stdout.ToString(), stderr.ToString());
	}

	private static ScriptedStores CreateStatefulLinkStores()
	{
		var stores = new ScriptedStores();
		ExternalTrackerLinkRecord? current = null;

		stores.ExternalTrackerLinkScript
			.On(nameof(IExternalTrackerLinkStore.GetAsync), _ => current)
			.On(nameof(IExternalTrackerLinkStore.CreateAsync), args =>
			{
				var req = (CreateExternalTrackerLinkRequest)args[2]!;
				if (current is not null)
				{
					throw new ExternalTrackerLinkConflictError(
						$"Initiative {current.InitiativeReference} already has a '{current.Provider}' External-tracker link.",
						current.InitiativeId,
						current.InitiativeReference,
						current.Provider,
						current.Id,
						current.ParentExternalId);
				}

				current = new ExternalTrackerLinkRecord(
					"link-1",
					"init-1",
					req.InitiativeId!,
					req.Provider!,
					req.ParentExternalId!,
					req.ManagedSubtaskId,
					null,
					null,
					"2026-12-19T00:00:00.000Z",
					"2026-12-19T00:00:00.000Z");
				return current;
			})
			.On(nameof(IExternalTrackerLinkStore.RelinkAsync), args =>
			{
				var req = (RelinkExternalTrackerLinkRequest)args[2]!;
				if (current is null)
				{
					throw new ExternalTrackerLinkException("No existing link.");
				}

				current = current with
				{
					ParentExternalId = req.ParentExternalId!,
					ManagedSubtaskId = null,
					LastPushAt = null,
					LastPushHash = null,
					UpdatedAt = "2026-12-19T00:05:00.000Z",
				};
				return current;
			})
			.On(nameof(IExternalTrackerLinkStore.UpdatePushMetadataAsync), args =>
			{
				var req = (UpdateExternalTrackerLinkPushRequest)args[2]!;
				if (current is null)
				{
					throw new ExternalTrackerLinkException("No existing link.");
				}

				current = current with
				{
					ManagedSubtaskId = req.ManagedSubtaskId ?? current.ManagedSubtaskId,
					LastPushAt = req.LastPushAt ?? "2026-12-19T00:10:00.000Z",
					LastPushHash = req.LastPushHash,
					UpdatedAt = "2026-12-19T00:10:00.000Z",
				};
				return current;
			})
			.On(nameof(IExternalTrackerLinkStore.DeleteAsync), _ =>
			{
				var existed = current is not null;
				current = null;
				return existed;
			});

		return stores;
	}

	private static HttpResponseMessage AsanaTaskOk(string gid, string name) => new(HttpStatusCode.OK)
	{
		Content = new StringContent(
			$$$"""{"data":{"gid":"{{{gid}}}","name":"{{{name}}}","completed":false,"permalink_url":"https://app.asana.com/0/123/{{{gid}}}"}}""",
			Encoding.UTF8,
			"application/json"),
	};

	[Test]
	public async Task Cli_asana_link_relink_show_and_unlink_lifecycle_with_stubbed_asana()
	{
		using var handler = new RecordingAsanaHandler(request =>
		{
			var uri = request.RequestUri!.AbsoluteUri;
			if (uri.Contains("1209876543210987", StringComparison.Ordinal))
			{
				return AsanaTaskOk("1209876543210987", "Original Parent");
			}

			if (uri.Contains("1202222222222222", StringComparison.Ordinal))
			{
				return AsanaTaskOk("1202222222222222", "Replacement Parent");
			}

			return new HttpResponseMessage(HttpStatusCode.NotFound);
		});
		using var httpClient = new HttpClient(handler);
		using var asanaClient = new AsanaApiClient(new StubCredentialProvider("test-pat"), httpClient);

		var stores = CreateStatefulLinkStores();
		await using var host = await FakeLocalHost.StartAsync(stores, asanaClient: asanaClient);
		var workspace = NewWorkspace("cli-lifecycle");

		// Show before link
		var showBefore = Run(workspace, host.Environment, "asana", "show", "INIT_1", "--json");
		await Assert.That(showBefore.Exit).IsEqualTo(0);
		await Assert.That(JsonElement.Parse(showBefore.Out).GetProperty("linked").GetBoolean()).IsFalse();
		await Assert.That(handler.Requests.Count).IsEqualTo(0);

		// Link by URL
		var linked = Run(workspace, host.Environment, "asana", "link", "INIT_1", "https://app.asana.com/1/999/project/888/task/1209876543210987/focus", "--json");
		await Assert.That(linked.Exit).IsEqualTo(0);
		using (var doc = JsonDocument.Parse(linked.Out))
		{
			await Assert.That(doc.RootElement.GetProperty("command").GetString()).IsEqualTo("asana-link");
			await Assert.That(doc.RootElement.GetProperty("link").GetProperty("parentExternalId").GetString()).IsEqualTo("1209876543210987");
			await Assert.That(doc.RootElement.GetProperty("verifiedTask").GetProperty("name").GetString()).IsEqualTo("Original Parent");
		}

		// Second link without explicit relink fails cleanly
		var duplicate = Run(workspace, host.Environment, "asana", "link", "INIT_1", "1202222222222222");
		await Assert.That(duplicate.Exit).IsNotEqualTo(0);
		await Assert.That(duplicate.Err).Contains("already has a 'asana' External-tracker link");

		// Explicit relink by raw GID
		var relinked = Run(workspace, host.Environment, "asana", "relink", "INIT_1", "1202222222222222");
		await Assert.That(relinked.Exit).IsEqualTo(0);
		await Assert.That(relinked.Out).Contains("Relinked INIT_1 to Asana task Replacement Parent (1202222222222222)");

		// Show after relink (still zero new Asana requests)
		var showAfter = Run(workspace, host.Environment, "asana", "show", "INIT_1");
		await Assert.That(showAfter.Exit).IsEqualTo(0);
		await Assert.That(showAfter.Out).Contains("Parent task GID: 1202222222222222");

		// Unlink deletes only Logbook record and sends zero Asana requests
		var requestsBeforeUnlink = handler.Requests.Count;
		var unlinked = Run(workspace, host.Environment, "asana", "unlink", "INIT_1", "--json");
		await Assert.That(unlinked.Exit).IsEqualTo(0);
		await Assert.That(JsonElement.Parse(unlinked.Out).GetProperty("unlinked").GetBoolean()).IsTrue();
		await Assert.That(handler.Requests.Count).IsEqualTo(requestsBeforeUnlink);
		await Assert.That(handler.Requests.All(r => r.Method == HttpMethod.Get)).IsTrue();
	}

	[Test]
	public async Task Classic_mcp_asana_link_relink_show_and_unlink_work_end_to_end()
	{
		using var handler = new RecordingAsanaHandler(request =>
			request.RequestUri!.AbsoluteUri.Contains("1201111111111111", StringComparison.Ordinal)
				? AsanaTaskOk("1201111111111111", "Classic Task A")
				: AsanaTaskOk("1202222222222222", "Classic Task B"));
		using var httpClient = new HttpClient(handler);
		using var asanaClient = new AsanaApiClient(new StubCredentialProvider("test-pat"), httpClient);

		var stores = CreateStatefulLinkStores();
		await using var host = await FakeLocalHost.StartAsync(stores, asanaClient: asanaClient);
		await using var mcp = McpProcess.Start(NewWorkspace("mcp-classic"), host.ShipyardHome, ["--no-code-mode"]);
		await mcp.InitializeAsync();

		var linkRes = await mcp.CallToolAsync("asana_link", new JsonObject
		{
			["initiativeId"] = "INIT_1",
			["target"] = "https://app.asana.com/0/123/1201111111111111/f",
		});
		var linkPayload = JsonNode.Parse(linkRes["content"]![0]!["text"]!.GetValue<string>())!;
		await Assert.That(linkRes["isError"]?.GetValue<bool>() ?? false).IsFalse();
		await Assert.That(linkPayload["link"]!["parentExternalId"]!.GetValue<string>()).IsEqualTo("1201111111111111");

		var relinkRes = await mcp.CallToolAsync("asana_relink", new JsonObject
		{
			["initiativeId"] = "INIT_1",
			["target"] = "1202222222222222",
		});
		var relinkPayload = JsonNode.Parse(relinkRes["content"]![0]!["text"]!.GetValue<string>())!;
		await Assert.That(relinkPayload["link"]!["parentExternalId"]!.GetValue<string>()).IsEqualTo("1202222222222222");

		var showRes = await mcp.CallToolAsync("asana_show", new JsonObject { ["initiativeId"] = "INIT_1" });
		var showPayload = JsonNode.Parse(showRes["content"]![0]!["text"]!.GetValue<string>())!;
		await Assert.That(showPayload["linked"]!.GetValue<bool>()).IsTrue();
		await Assert.That(showPayload["link"]!["parentExternalId"]!.GetValue<string>()).IsEqualTo("1202222222222222");

		var countBeforeUnlink = handler.Requests.Count;
		var unlinkRes = await mcp.CallToolAsync("asana_unlink", new JsonObject { ["initiativeId"] = "INIT_1" });
		var unlinkPayload = JsonNode.Parse(unlinkRes["content"]![0]!["text"]!.GetValue<string>())!;
		await Assert.That(unlinkPayload["unlinked"]!.GetValue<bool>()).IsTrue();
		await Assert.That(handler.Requests.Count).IsEqualTo(countBeforeUnlink);
		await Assert.That(handler.Requests.All(r => r.Method == HttpMethod.Get)).IsTrue();
	}

	[Test]
	public async Task Code_mode_mcp_discovers_and_executes_asana_link_relink_show_and_unlink()
	{
		using var handler = new RecordingAsanaHandler(request =>
			request.RequestUri!.AbsoluteUri.Contains("1203333333333333", StringComparison.Ordinal)
				? AsanaTaskOk("1203333333333333", "CodeMode Task A")
				: AsanaTaskOk("1204444444444444", "CodeMode Task B"));
		using var httpClient = new HttpClient(handler);
		using var asanaClient = new AsanaApiClient(new StubCredentialProvider("test-pat"), httpClient);

		var stores = CreateStatefulLinkStores();
		await using var host = await FakeLocalHost.StartAsync(stores, asanaClient: asanaClient);
		var workspace = NewWorkspace("mcp-codemode");
		await using var mcp = McpProcess.Start(workspace, host.ShipyardHome, ["--code-mode"]);
		await mcp.InitializeAsync();

		var searchRes = await mcp.CallToolAsync("search_api", new JsonObject { ["query"] = "asana" });
		var searchPayload = JsonNode.Parse(searchRes["content"]![0]!["text"]!.GetValue<string>())!;
		var ops = searchPayload["operations"]!.AsArray().Select(op => op!["operation"]!.GetValue<string>()).ToArray();
		await Assert.That(ops).IsEquivalentTo([
			"entities.asanaShow",
			"entities.asanaPreview",
			"entities.asanaCredentialStatus",
			"entities.asanaBoards",
			"entities.asanaColumns",
			"entities.asanaLink",
			"entities.asanaRelink",
			"entities.asanaUnlink",
			"entities.asanaPush",
			"entities.projectSettingsSetAsana",
			"entities.projectSettingsClear",
			"entities.asanaPushToBoard",
		]);

		var writeScript = """
			const linked = await logbook.entities.asanaLink({
				initiativeId: "INIT_1",
				target: "https://app.asana.com/0/123/1203333333333333",
			});
			const relinked = await logbook.entities.asanaRelink({
				initiativeId: "INIT_1",
				target: "1204444444444444",
			});
			const shown = await logbook.entities.asanaShow({ initiativeId: "INIT_1" });
			const unlinked = await logbook.entities.asanaUnlink({ initiativeId: "INIT_1" });
			return {
				linkedGid: linked.link.parentExternalId,
				relinkedGid: relinked.link.parentExternalId,
				shownLinked: shown.linked,
				unlinked: unlinked.unlinked,
			};
			""";
		var writeRes = await mcp.CallToolAsync("run_code_write", new JsonObject
		{
			["project"] = workspace,
			["code"] = writeScript,
		});
		var writePayload = JsonNode.Parse(writeRes["content"]![0]!["text"]!.GetValue<string>())!;
		await Assert.That(writePayload["ok"]!.GetValue<bool>()).IsTrue();
		await Assert.That(writePayload["value"]!["linkedGid"]!.GetValue<string>()).IsEqualTo("1203333333333333");
		await Assert.That(writePayload["value"]!["relinkedGid"]!.GetValue<string>()).IsEqualTo("1204444444444444");
		await Assert.That(writePayload["value"]!["shownLinked"]!.GetValue<bool>()).IsTrue();
		await Assert.That(writePayload["value"]!["unlinked"]!.GetValue<bool>()).IsTrue();
		await Assert.That(handler.Requests.Count).IsEqualTo(2);
		await Assert.That(handler.Requests.All(r => r.Method == HttpMethod.Get)).IsTrue();
	}

	private static EntityRecord MakeEntity(string id, string reference, string kind, string title, string status) => new(
		Id: id,
		Reference: reference,
		ShortReference: reference,
		CreatedBy: "user-1",
		UpdatedBy: "user-1",
		Kind: kind,
		Title: title,
		Status: status,
		Body: $"Body for {reference}",
		BodySource: "markdown",
		Category: null,
		Priority: null,
		Type: null,
		Revision: 1,
		ContentHash: $"hash-{id}",
		CreatedAt: "2026-12-18T12:00:00Z",
		UpdatedAt: "2026-12-18T12:00:00Z");

	private static InitiativeBundle SampleInitiativeBundle()
	{
		var initiative = MakeEntity("init-1", "INIT_1", "initiative", "Asana Progress Sync", "active");
		var doneIssue = MakeEntity("iss-1", "ISS_1", "issue", "Ship link store", "done");
		var inProgressIssue = MakeEntity("iss-2", "ISS_2", "issue", "Build dry-run preview", "in-progress");
		var todoIssue = MakeEntity("iss-3", "ISS_3", "issue", "Implement manual push", "todo");
		var deferredIssue = MakeEntity("iss-4", "ISS_4", "issue", "Later enhancement", "deferred");
		var prd = MakeEntity("prd-1", "PRD_1", "prd", "Internal PRD", "in-progress");

		return new InitiativeBundle(
			Initiative: initiative,
			Entities: [initiative, doneIssue, inProgressIssue, todoIssue, deferredIssue, prd],
			Prds: [prd],
			UserStories: [],
			Adrs: [],
			Issues: [doneIssue, inProgressIssue, todoIssue, deferredIssue],
			FixLinks: [],
			SubIssueLinks: [],
			BlockerLinks: [],
			ConstrainsLinks: [],
			VersionCoverage: []);
	}

	[Test]
	public async Task Cli_asana_preview_dry_run_renders_summary_and_sends_zero_asana_requests()
	{
		using var handler = new RecordingAsanaHandler(_ => throw new InvalidOperationException("Preview must never call Asana."));
		using var httpClient = new HttpClient(handler);
		using var asanaClient = new AsanaApiClient(new StubCredentialProvider(null), httpClient);

		var stores = CreateStatefulLinkStores();
		stores.EntityScript.Returns(nameof(IEntityStore.GetInitiativeBundleAsync), SampleInitiativeBundle());
		stores.ExternalTrackerLinkScript.On(nameof(IExternalTrackerLinkStore.GetAsync), _ => new ExternalTrackerLinkRecord(
			"link-1",
			"init-1",
			"INIT_1",
			"asana",
			"1209876543210987",
			"sub-42",
			null,
			null,
			"2026-12-19T00:00:00.000Z",
			"2026-12-19T00:00:00.000Z"));

		await using var host = await FakeLocalHost.StartAsync(stores, asanaClient: asanaClient);
		var workspace = NewWorkspace("cli-preview");

		var jsonRun = Run(workspace, host.Environment, "asana", "preview", "INIT_1", "--dry-run", "--json");
		await Assert.That(jsonRun.Exit).IsEqualTo(0);
		using (var doc = JsonDocument.Parse(jsonRun.Out))
		{
			await Assert.That(doc.RootElement.GetProperty("command").GetString()).IsEqualTo("asana-preview");
			await Assert.That(doc.RootElement.GetProperty("dryRun").GetBoolean()).IsTrue();
			await Assert.That(doc.RootElement.GetProperty("linked").GetBoolean()).IsTrue();
			await Assert.That(doc.RootElement.GetProperty("link").GetProperty("parentExternalId").GetString()).IsEqualTo("1209876543210987");
			await Assert.That(doc.RootElement.GetProperty("summary").GetProperty("counts").GetProperty("activeTotal").GetInt32()).IsEqualTo(3);
			await Assert.That(doc.RootElement.GetProperty("summary").GetProperty("counts").GetProperty("deferred").GetInt32()).IsEqualTo(1);
			await Assert.That(doc.RootElement.GetProperty("htmlNotes").GetString()).Contains("ISS_1").And.DoesNotContain("PRD_1");
			await Assert.That(doc.RootElement.GetProperty("contentHash").GetString()!.Length).IsEqualTo(64);
		}

		var humanRun = Run(workspace, host.Environment, "asana", "preview", "INIT_1", "--dry-run");
		await Assert.That(humanRun.Exit).IsEqualTo(0);
		await Assert.That(humanRun.Out).Contains("Dry-run Asana Progress summary preview");
		await Assert.That(humanRun.Out).Contains("1/3 active issues done");
		await Assert.That(humanRun.Out).Contains("Deferred: 1");
		await Assert.That(humanRun.Out).Contains("linked to Asana parent 1209876543210987");
		await Assert.That(humanRun.Out).Contains("<body>");
		await Assert.That(handler.Requests.Count).IsEqualTo(0);
	}

	[Test]
	public async Task Classic_and_code_mode_mcp_asana_preview_return_summary_with_zero_asana_requests()
	{
		using var handler = new RecordingAsanaHandler(_ => throw new InvalidOperationException("Preview must never call Asana."));
		using var httpClient = new HttpClient(handler);
		using var asanaClient = new AsanaApiClient(new StubCredentialProvider(null), httpClient);

		var stores = CreateStatefulLinkStores();
		stores.EntityScript.Returns(nameof(IEntityStore.GetInitiativeBundleAsync), SampleInitiativeBundle());

		await using var host = await FakeLocalHost.StartAsync(stores, asanaClient: asanaClient);

		// Classic MCP
		await using var classicMcp = McpProcess.Start(NewWorkspace("mcp-classic-preview"), host.ShipyardHome, ["--no-code-mode"]);
		await classicMcp.InitializeAsync();

		var classicRes = await classicMcp.CallToolAsync("asana_preview", new JsonObject { ["initiativeId"] = "INIT_1" });
		await Assert.That(classicRes["isError"]?.GetValue<bool>() ?? false).IsFalse();
		var classicPayload = JsonNode.Parse(classicRes["content"]![0]!["text"]!.GetValue<string>())!;
		await Assert.That(classicPayload["dryRun"]!.GetValue<bool>()).IsTrue();
		await Assert.That(classicPayload["linked"]!.GetValue<bool>()).IsFalse();
		await Assert.That(classicPayload["summary"]!["counts"]!["activeTotal"]!.GetValue<int>()).IsEqualTo(3);
		await Assert.That(classicPayload["htmlNotes"]!.GetValue<string>()).Contains("ISS_2").And.DoesNotContain("PRD_1");
		await Assert.That(classicPayload["contentHash"]!.GetValue<string>().Length).IsEqualTo(64);

		// Code Mode MCP (run_code_read proves it is read-only)
		var workspace = NewWorkspace("mcp-codemode-preview");
		await using var codeModeMcp = McpProcess.Start(workspace, host.ShipyardHome, ["--code-mode"]);
		await codeModeMcp.InitializeAsync();

		var readRes = await codeModeMcp.CallToolAsync("run_code_read", new JsonObject
		{
			["project"] = workspace,
			["code"] = """
				const preview = await logbook.entities.asanaPreview({ initiativeId: "INIT_1" });
				return {
					dryRun: preview.dryRun,
					linked: preview.linked,
					activeTotal: preview.summary.counts.activeTotal,
					deferred: preview.summary.counts.deferred,
					hasHtml: preview.htmlNotes.startsWith("<body>"),
					hashLen: preview.contentHash.length,
				};
				""",
		});
		var readPayload = JsonNode.Parse(readRes["content"]![0]!["text"]!.GetValue<string>())!;
		await Assert.That(readPayload["ok"]!.GetValue<bool>()).IsTrue();
		await Assert.That(readPayload["value"]!["dryRun"]!.GetValue<bool>()).IsTrue();
		await Assert.That(readPayload["value"]!["linked"]!.GetValue<bool>()).IsFalse();
		await Assert.That(readPayload["value"]!["activeTotal"]!.GetValue<int>()).IsEqualTo(3);
		await Assert.That(readPayload["value"]!["deferred"]!.GetValue<int>()).IsEqualTo(1);
		await Assert.That(readPayload["value"]!["hasHtml"]!.GetValue<bool>()).IsTrue();
		await Assert.That(readPayload["value"]!["hashLen"]!.GetValue<int>()).IsEqualTo(64);
		await Assert.That(handler.Requests.Count).IsEqualTo(0);
	}

	private static InitiativeBundle SampleInitiativeBundle(string initiativeStatus)
	{
		var initiative = MakeEntity("init-1", "INIT_1", "initiative", "Asana Progress Sync", initiativeStatus);
		var doneIssue = MakeEntity("iss-1", "ISS_1", "issue", "Ship link store", "done");
		var todoIssue = MakeEntity("iss-2", "ISS_2", "issue", "Implement manual push", "todo");

		return new InitiativeBundle(
			Initiative: initiative,
			Entities: [initiative, doneIssue, todoIssue],
			Prds: [],
			UserStories: [],
			Adrs: [],
			Issues: [doneIssue, todoIssue],
			FixLinks: [],
			SubIssueLinks: [],
			BlockerLinks: [],
			ConstrainsLinks: [],
			VersionCoverage: []);
	}

	[Test]
	public async Task Cli_asana_push_covers_first_push_subsequent_push_404_recreation_done_reopen_dry_run_and_missing_token()
	{
		var nextSubtaskNumber = 1;
		var returnNotFoundOnPut = false;
		var initiativeStatus = "active";

		using var handler = new RecordingAsanaHandler(request =>
		{
			var uri = request.RequestUri!.AbsoluteUri;
			if (request.Method == HttpMethod.Get && uri.Contains("1209876543210987", StringComparison.Ordinal))
			{
				return AsanaTaskOk("1209876543210987", "Parent Initiative");
			}

			if (request.Method == HttpMethod.Post && uri.Contains("/tasks/1209876543210987/subtasks", StringComparison.Ordinal))
			{
				var body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
				var completed = JsonElement.Parse(body).GetProperty("data").GetProperty("completed").GetBoolean();
				var gid = $"120555555555550{nextSubtaskNumber++}";
				return new HttpResponseMessage(HttpStatusCode.Created)
				{
					Content = new StringContent(
						$$$"""{"data":{"gid":"{{{gid}}}","name":"Logbook Progress: Asana Progress Sync (INIT_1)","completed":{{{(completed ? "true" : "false")}}},"permalink_url":"https://app.asana.com/0/123/{{{gid}}}"}}""",
						Encoding.UTF8,
						"application/json"),
				};
			}

			if (request.Method == HttpMethod.Put)
			{
				if (returnNotFoundOnPut)
				{
					return new HttpResponseMessage(HttpStatusCode.NotFound)
					{
						Content = new StringContent("""{"errors":[{"message":"Unknown object"}]}""", Encoding.UTF8, "application/json"),
					};
				}

				var body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
				var completed = JsonElement.Parse(body).GetProperty("data").GetProperty("completed").GetBoolean();
				return new HttpResponseMessage(HttpStatusCode.OK)
				{
					Content = new StringContent(
						$$$"""{"data":{"gid":"1205555555555501","name":"Logbook Progress: Asana Progress Sync (INIT_1)","completed":{{{(completed ? "true" : "false")}}},"permalink_url":"https://app.asana.com/0/123/1205555555555501"}}""",
						Encoding.UTF8,
						"application/json"),
				};
			}

			return new HttpResponseMessage(HttpStatusCode.NotFound);
		});
		using var httpClient = new HttpClient(handler);
		using var asanaClient = new AsanaApiClient(new StubCredentialProvider("test-pat"), httpClient);

		var stores = CreateStatefulLinkStores();
		stores.EntityScript.On(nameof(IEntityStore.GetInitiativeBundleAsync), _ => SampleInitiativeBundle(initiativeStatus));

		await using var host = await FakeLocalHost.StartAsync(stores, asanaClient: asanaClient);
		var workspace = NewWorkspace("cli-push");

		// Link initiative
		var linked = Run(workspace, host.Environment, "asana", "link", "INIT_1", "1209876543210987");
		await Assert.That(linked.Exit).IsEqualTo(0);

		// Dry-run push performs zero Asana requests
		var beforeDryRun = handler.Requests.Count;
		var dryRun = Run(workspace, host.Environment, "asana", "push", "INIT_1", "--dry-run", "--json");
		await Assert.That(dryRun.Exit).IsEqualTo(0);
		await Assert.That(JsonElement.Parse(dryRun.Out).GetProperty("dryRun").GetBoolean()).IsTrue();
		await Assert.That(handler.Requests.Count).IsEqualTo(beforeDryRun);

		// First push creates Managed tracker subtask
		var firstPush = Run(workspace, host.Environment, "asana", "push", "INIT_1", "--json");
		await Assert.That(firstPush.Exit).IsEqualTo(0);
		using (var doc = JsonDocument.Parse(firstPush.Out))
		{
			await Assert.That(doc.RootElement.GetProperty("command").GetString()).IsEqualTo("asana-push");
			await Assert.That(doc.RootElement.GetProperty("created").GetBoolean()).IsTrue();
			await Assert.That(doc.RootElement.GetProperty("recreated").GetBoolean()).IsFalse();
			await Assert.That(doc.RootElement.GetProperty("completed").GetBoolean()).IsFalse();
			await Assert.That(doc.RootElement.GetProperty("link").GetProperty("managedSubtaskId").GetString()).IsEqualTo("1205555555555501");
		}

		// Subsequent push with initiative done marks subtask complete
		initiativeStatus = "done";
		var donePush = Run(workspace, host.Environment, "asana", "push", "INIT_1", "--json");
		await Assert.That(donePush.Exit).IsEqualTo(0);
		using (var doc = JsonDocument.Parse(donePush.Out))
		{
			await Assert.That(doc.RootElement.GetProperty("created").GetBoolean()).IsFalse();
			await Assert.That(doc.RootElement.GetProperty("recreated").GetBoolean()).IsFalse();
			await Assert.That(doc.RootElement.GetProperty("completed").GetBoolean()).IsTrue();
			await Assert.That(doc.RootElement.GetProperty("subtask").GetProperty("completed").GetBoolean()).IsTrue();
		}

		// Reopen to active and simulate 404 on PUT -> recreates subtask with completed=false
		initiativeStatus = "active";
		returnNotFoundOnPut = true;
		var recreatedPush = Run(workspace, host.Environment, "asana", "push", "INIT_1");
		await Assert.That(recreatedPush.Exit).IsEqualTo(0);
		await Assert.That(recreatedPush.Out).Contains("Recreated Managed tracker subtask (previous subtask returned 404) 1205555555555502");
		await Assert.That(recreatedPush.Out).Contains("Completed: false");

		// Missing token fails cleanly
		using var missingTokenHandler = new RecordingAsanaHandler(_ => throw new InvalidOperationException("Must not call HTTP without token."));
		using var missingTokenHttp = new HttpClient(missingTokenHandler);
		using var missingTokenAsana = new AsanaApiClient(new StubCredentialProvider(null), missingTokenHttp);
		var missingTokenStores = CreateStatefulLinkStores();
		missingTokenStores.EntityScript.Returns(nameof(IEntityStore.GetInitiativeBundleAsync), SampleInitiativeBundle("active"));
		missingTokenStores.ExternalTrackerLinkScript.On(nameof(IExternalTrackerLinkStore.GetAsync), _ => new ExternalTrackerLinkRecord(
			"link-1", "init-1", "INIT_1", "asana", "1209876543210987", null, null, null, "2026-12-19T00:00:00.000Z", "2026-12-19T00:00:00.000Z"));
		await using var missingTokenHost = await FakeLocalHost.StartAsync(missingTokenStores, asanaClient: missingTokenAsana);

		var missingTokenRun = Run(workspace, missingTokenHost.Environment, "asana", "push", "INIT_1");
		await Assert.That(missingTokenRun.Exit).IsNotEqualTo(0);
		await Assert.That(missingTokenRun.Err).Contains("No Asana Personal Access Token is configured");
		await Assert.That(missingTokenHandler.Requests.Count).IsEqualTo(0);
	}

	[Test]
	public async Task Classic_and_code_mode_mcp_asana_push_work_end_to_end()
	{
		using var handler = new RecordingAsanaHandler(request =>
		{
			if (request.Method == HttpMethod.Get)
			{
				return AsanaTaskOk("1209876543210987", "Parent Task");
			}

			if (request.Method == HttpMethod.Post)
			{
				return new HttpResponseMessage(HttpStatusCode.Created)
				{
					Content = new StringContent(
						"""{"data":{"gid":"1207777777777777","name":"Logbook Progress: Asana Progress Sync (INIT_1)","completed":false,"permalink_url":"https://app.asana.com/0/123/1207777777777777"}}""",
						Encoding.UTF8,
						"application/json"),
				};
			}

			return new HttpResponseMessage(HttpStatusCode.OK)
			{
				Content = new StringContent(
					"""{"data":{"gid":"1207777777777777","name":"Logbook Progress: Asana Progress Sync (INIT_1)","completed":false,"permalink_url":"https://app.asana.com/0/123/1207777777777777"}}""",
					Encoding.UTF8,
					"application/json"),
			};
		});
		using var httpClient = new HttpClient(handler);
		using var asanaClient = new AsanaApiClient(new StubCredentialProvider("test-pat"), httpClient);

		var stores = CreateStatefulLinkStores();
		stores.EntityScript.Returns(nameof(IEntityStore.GetInitiativeBundleAsync), SampleInitiativeBundle("active"));
		await using var host = await FakeLocalHost.StartAsync(stores, asanaClient: asanaClient);

		// Classic MCP: link + first push
		await using var classicMcp = McpProcess.Start(NewWorkspace("mcp-classic-push"), host.ShipyardHome, ["--no-code-mode"]);
		await classicMcp.InitializeAsync();

		await classicMcp.CallToolAsync("asana_link", new JsonObject { ["initiativeId"] = "INIT_1", ["target"] = "1209876543210987" });
		var pushRes = await classicMcp.CallToolAsync("asana_push", new JsonObject { ["initiativeId"] = "INIT_1" });
		await Assert.That(pushRes["isError"]?.GetValue<bool>() ?? false).IsFalse();
		var pushPayload = JsonNode.Parse(pushRes["content"]![0]!["text"]!.GetValue<string>())!;
		await Assert.That(pushPayload["created"]!.GetValue<bool>()).IsTrue();
		await Assert.That(pushPayload["recreated"]!.GetValue<bool>()).IsFalse();
		await Assert.That(pushPayload["link"]!["managedSubtaskId"]!.GetValue<string>()).IsEqualTo("1207777777777777");

		// Code Mode MCP: subsequent push via run_code_write
		var workspace = NewWorkspace("mcp-codemode-push");
		await using var codeModeMcp = McpProcess.Start(workspace, host.ShipyardHome, ["--code-mode"]);
		await codeModeMcp.InitializeAsync();

		var writeRes = await codeModeMcp.CallToolAsync("run_code_write", new JsonObject
		{
			["project"] = workspace,
			["code"] = """
				const pushed = await logbook.entities.asanaPush({ initiativeId: "INIT_1" });
				return {
					created: pushed.created,
					recreated: pushed.recreated,
					subtaskGid: pushed.subtask.gid,
					lastPushHashLen: pushed.link.lastPushHash.length,
				};
				""",
		});
		var writePayload = JsonNode.Parse(writeRes["content"]![0]!["text"]!.GetValue<string>())!;
		await Assert.That(writePayload["ok"]!.GetValue<bool>()).IsTrue();
		await Assert.That(writePayload["value"]!["created"]!.GetValue<bool>()).IsFalse();
		await Assert.That(writePayload["value"]!["recreated"]!.GetValue<bool>()).IsFalse();
		await Assert.That(writePayload["value"]!["subtaskGid"]!.GetValue<string>()).IsEqualTo("1207777777777777");
		await Assert.That(writePayload["value"]!["lastPushHashLen"]!.GetValue<int>()).IsEqualTo(64);
	}
}
