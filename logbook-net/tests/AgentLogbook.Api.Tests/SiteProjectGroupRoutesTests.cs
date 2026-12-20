using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using AgentLogbook.Api.Auth;
using AgentLogbook.Core.ProjectGroups;
using AgentLogbook.Core.Rpc;
using Microsoft.AspNetCore.Http;

namespace AgentLogbook.Api.Tests;

/// <summary>
/// HTTP Site API and SSE live-refresh tests for project groups and project discovery payloads.
/// </summary>
public class SiteProjectGroupRoutesTests
{
	private sealed class TokenTenantAuthProvider(IReadOnlyDictionary<string, ApiIdentity> identities) : IAuthProvider
	{
		public bool RequiresLoopback => false;

		public object Metadata { get; } = new { mode = "token" };

		public ValueTask<ApiIdentity?> AuthenticateAsync(HttpContext context)
		{
			var header = context.Request.Headers.Authorization.FirstOrDefault();
			if (header is null || !header.StartsWith("Bearer ", StringComparison.Ordinal))
			{
				return ValueTask.FromResult<ApiIdentity?>(null);
			}

			var token = header["Bearer ".Length..].Trim();
			return ValueTask.FromResult(identities.TryGetValue(token, out var identity) ? identity : null);
		}
	}

	private static ProjectGroupRecord SampleGroup(string id = "grp-1", string name = "Shipyard", IReadOnlyList<string>? projectIds = null) =>
		new(
			id,
			name,
			"Tools umbrella",
			"teal",
			"anchor",
			1,
			projectIds ?? [],
			"2026-12-20T10:00:00.000Z",
			"2026-12-20T10:00:00.000Z");

	private static async Task<(HttpResponseMessage Response, StreamReader Reader)> OpenEventsAsync(
		HttpClient client,
		CancellationToken cancellationToken,
		string? bearerToken = null)
	{
		using var request = new HttpRequestMessage(HttpMethod.Get, "/events");
		if (bearerToken is not null)
		{
			request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
		}

		var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var reader = new StreamReader(await response.Content.ReadAsStreamAsync(cancellationToken), Encoding.UTF8);
		var connected = await ReadEventDataAsync(reader, cancellationToken);
		await Assert.That(connected.GetProperty("type").GetString()).IsEqualTo("connected");
		return (response, reader);
	}

	private static async Task<JsonElement> ReadEventDataAsync(StreamReader reader, CancellationToken cancellationToken)
	{
		while (true)
		{
			var line = await reader.ReadLineAsync(cancellationToken)
				?? throw new InvalidOperationException("SSE stream ended before an event arrived.");
			if (line.StartsWith("data: ", StringComparison.Ordinal))
			{
				return JsonElement.Parse(line["data: ".Length..]);
			}
		}
	}

	[Test]
	public async Task Projects_and_project_groups_get_routes_return_discovery_groups_group_ids_and_isolate_tenants()
	{
		var group = SampleGroup("grp-1", "Shipyard", ["proj-1"]);
		var stores = new FakeStores();
		stores.Entity.Returns("GetProjectDiscoveryAsync", new ProjectDiscovery("available")
		{
			Projects =
			[
				new ProjectRollup(Wire.Read<EntityRecord>("""{"id":"proj-1","kind":"project","title":"Logbook"}"""), 1, 2, 1, "grp-1"),
				new ProjectRollup(Wire.Read<EntityRecord>("""{"id":"proj-2","kind":"project","title":"Standalone"}"""), 0, 0, 0, null),
			],
			Groups = [group],
		});
		stores.ProjectGroups.Returns("ListAsync", (IReadOnlyList<ProjectGroupRecord>)[group]);

		await using var host = await TestApi.StartAsync(stores, "site-user");
		using var client = new HttpClient { BaseAddress = host.Url };

		var discovery = JsonElement.Parse(await client.GetStringAsync("/api/projects"));
		await Assert.That(discovery.GetProperty("kind").GetString()).IsEqualTo("available");
		await Assert.That(discovery.GetProperty("groups")[0].GetProperty("id").GetString()).IsEqualTo("grp-1");
		await Assert.That(discovery.GetProperty("projects")[0].GetProperty("groupId").GetString()).IsEqualTo("grp-1");
		await Assert.That(discovery.GetProperty("projects")[1].GetProperty("groupId").ValueKind).IsEqualTo(JsonValueKind.Null);

		var groups = JsonElement.Parse(await client.GetStringAsync("/api/project-groups"));
		await Assert.That(groups.GetProperty("groups")[0].GetProperty("name").GetString()).IsEqualTo("Shipyard");

		var otherTenant = JsonElement.Parse(await client.GetStringAsync("/api/project-groups?tenant=other"));
		await Assert.That(otherTenant.GetProperty("kind").GetString()).IsEqualTo("unavailable");
	}

	[Test]
	public async Task Project_group_post_routes_support_crud_membership_validation_errors_and_method_checks()
	{
		var stores = new FakeStores();
		stores.ProjectGroups
			.On("CreateAsync", args =>
			{
				var request = (CreateProjectGroupRequest)args[1]!;
				return new ProjectGroupRecord("grp-1", request.Name, request.Description, request.Color!, request.Icon!, request.SortOrder, [], "2026-12-20T10:00:00.000Z", "2026-12-20T10:00:00.000Z", ParentGroupId: request.ParentGroupId);
			})
			.On("EditAsync", args =>
			{
				var request = (EditProjectGroupRequest)args[2]!;
				return new ProjectGroupRecord((string)args[1]!, request.Name ?? "Shipyard", request.Description, request.Color ?? "teal", request.Icon ?? "anchor", request.SortOrder ?? 1, [], "2026-12-20T10:00:00.000Z", "2026-12-20T10:05:00.000Z", ParentGroupId: request.ClearParentGroup ? null : request.ParentGroupId);
			})
			.Returns("AssignProjectAsync", SampleGroup("grp-1", "Shipyard", ["proj-1"]))
			.Returns("UnassignProjectAsync", true)
			.Returns("DeleteAsync", true);

		await using var host = await TestApi.StartAsync(stores, "site-user");
		using var client = new HttpClient { BaseAddress = host.Url };

		using var wrongMethod = await client.GetAsync("/api/project-groups/create");
		await Assert.That(wrongMethod.StatusCode).IsEqualTo(HttpStatusCode.MethodNotAllowed);

		using var badTenant = await client.PostAsJsonAsync("/api/project-groups/create?tenant=other", new { name = "Shipyard" });
		await Assert.That(badTenant.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);

		using var badJson = await client.PostAsync("/api/project-groups/create", new StringContent("{bad", Encoding.UTF8, "application/json"));
		await Assert.That(badJson.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);

		using var invalidColor = await client.PostAsJsonAsync("/api/project-groups/create", new { name = "Shipyard", color = "neon" });
		await Assert.That(invalidColor.StatusCode).IsEqualTo(HttpStatusCode.UnprocessableEntity);
		var invalidError = JsonElement.Parse(await invalidColor.Content.ReadAsStringAsync());
		await Assert.That(invalidError.GetProperty("error").GetString()).Contains("Unsupported project group color");

		var parentId = "11111111-1111-4111-8111-111111111111";
		using var createdResp = await client.PostAsJsonAsync("/api/project-groups/create", new { name = "Shipyard", color = "teal", icon = "anchor", sortOrder = 1, parentGroupId = parentId });
		await Assert.That(createdResp.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var created = JsonElement.Parse(await createdResp.Content.ReadAsStringAsync());
		await Assert.That(created.GetProperty("result").GetProperty("id").GetString()).IsEqualTo("grp-1");
		await Assert.That(created.GetProperty("result").GetProperty("parentGroupId").GetString()).IsEqualTo(parentId);
		await Assert.That(created.GetProperty("event").GetProperty("affectsProjectSummary").GetBoolean()).IsTrue();

		using var editedResp = await client.PostAsJsonAsync("/api/project-groups/edit", new { groupId = "grp-1", name = "Core Shipyard", clearParentGroup = true });
		await Assert.That(editedResp.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var edited = JsonElement.Parse(await editedResp.Content.ReadAsStringAsync());
		await Assert.That(edited.GetProperty("result").GetProperty("name").GetString()).IsEqualTo("Core Shipyard");
		await Assert.That(edited.GetProperty("result").GetProperty("parentGroupId").ValueKind).IsEqualTo(JsonValueKind.Null);

		using var conflictingParentResp = await client.PostAsJsonAsync("/api/project-groups/edit", new { groupId = "grp-1", parentGroupId = parentId, clearParentGroup = true });
		await Assert.That(conflictingParentResp.StatusCode).IsEqualTo(HttpStatusCode.UnprocessableEntity);

		using var assignedResp = await client.PostAsJsonAsync("/api/project-groups/assign", new { groupId = "grp-1", projectId = "proj-1" });
		await Assert.That(assignedResp.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var assigned = JsonElement.Parse(await assignedResp.Content.ReadAsStringAsync());
		await Assert.That(assigned.GetProperty("result").GetProperty("projectIds")[0].GetString()).IsEqualTo("proj-1");

		using var unassignedResp = await client.PostAsJsonAsync("/api/project-groups/unassign", new { projectId = "proj-1" });
		await Assert.That(unassignedResp.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var unassigned = JsonElement.Parse(await unassignedResp.Content.ReadAsStringAsync());
		await Assert.That(unassigned.GetProperty("result").GetProperty("removed").GetBoolean()).IsTrue();

		using var deletedResp = await client.PostAsJsonAsync("/api/project-groups/delete", new { groupId = "grp-1" });
		await Assert.That(deletedResp.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var deleted = JsonElement.Parse(await deletedResp.Content.ReadAsStringAsync());
		await Assert.That(deleted.GetProperty("result").GetProperty("removed").GetBoolean()).IsTrue();
	}

	[Test]
	public async Task Group_mutations_over_site_http_and_rpc_emit_tenant_scoped_live_refresh_events_and_skip_no_ops()
	{
		var stores = new FakeStores();
		stores.ProjectGroups
			.On("CreateAsync", args =>
			{
				var request = (CreateProjectGroupRequest)args[1]!;
				return SampleGroup("grp-new", request.Name);
			})
			.On("AssignProjectAsync", args => SampleGroup((string)args[1]!, "Shipyard", [(string)args[2]!]))
			.On("DeleteAsync", args => (string)args[1]! != "grp-missing")
			.On("UnassignProjectAsync", args => (string)args[1]! != "proj-missing");

		var auth = new TokenTenantAuthProvider(new Dictionary<string, ApiIdentity>(StringComparer.Ordinal)
		{
			["token-alpha"] = new("tenant-alpha", "user-alpha", null),
			["token-beta"] = new("tenant-beta", "user-beta", null),
		});

		await using var host = await TestApi.StartAsync(stores, auth: auth);
		using var alphaStream = new HttpClient { BaseAddress = host.Url, Timeout = Timeout.InfiniteTimeSpan };
		using var betaStream = new HttpClient { BaseAddress = host.Url, Timeout = Timeout.InfiniteTimeSpan };
		using var apiClient = new HttpClient { BaseAddress = host.Url };
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

		var (alphaResponse, alphaReader) = await OpenEventsAsync(alphaStream, timeout.Token, bearerToken: "token-alpha");
		using var _alphaResponse = alphaResponse;
		using var _alphaReader = alphaReader;
		var (betaResponse, betaReader) = await OpenEventsAsync(betaStream, timeout.Token, bearerToken: "token-beta");
		using var _betaResponse = betaResponse;
		using var _betaReader = betaReader;

		// 1. Site HTTP create in tenant-alpha
		using var createRequest = new HttpRequestMessage(HttpMethod.Post, "/api/project-groups/create")
		{
			Content = JsonContent.Create(new { name = "Shipyard" }),
		};
		createRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "token-alpha");
		using var createResponse = await apiClient.SendAsync(createRequest, timeout.Token);
		await Assert.That(createResponse.StatusCode).IsEqualTo(HttpStatusCode.OK);

		// 2. No-op delete & no-op unassign in tenant-alpha should NOT emit events
		using var noopDelete = new HttpRequestMessage(HttpMethod.Post, "/api/project-groups/delete")
		{
			Content = JsonContent.Create(new { groupId = "grp-missing" }),
		};
		noopDelete.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "token-alpha");
		await apiClient.SendAsync(noopDelete, timeout.Token);

		using var noopUnassign = new HttpRequestMessage(HttpMethod.Post, "/api/project-groups/unassign")
		{
			Content = JsonContent.Create(new { projectId = "proj-missing" }),
		};
		noopUnassign.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "token-alpha");
		await apiClient.SendAsync(noopUnassign, timeout.Token);

		// 3. RPC assign in tenant-alpha
		using var rpcAssign = new HttpRequestMessage(HttpMethod.Post, RpcWire.Path)
		{
			Content = JsonContent.Create(new
			{
				jsonrpc = "2.0",
				id = 1,
				method = ProjectGroupRpc.AssignMethod,
				@params = new { groupId = "grp-new", projectId = "proj-1" },
			}),
		};
		rpcAssign.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "token-alpha");
		await apiClient.SendAsync(rpcAssign, timeout.Token);

		// 4. RPC create in tenant-beta (must only go to beta)
		using var betaCreate = new HttpRequestMessage(HttpMethod.Post, RpcWire.Path)
		{
			Content = JsonContent.Create(new
			{
				jsonrpc = "2.0",
				id = 2,
				method = ProjectGroupRpc.CreateMethod,
				@params = new { name = "Beta Group" },
			}),
		};
		betaCreate.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "token-beta");
		await apiClient.SendAsync(betaCreate, timeout.Token);

		var alphaEvent1 = await ReadEventDataAsync(alphaReader, timeout.Token);
		var alphaEvent2 = await ReadEventDataAsync(alphaReader, timeout.Token);
		var betaEvent = await ReadEventDataAsync(betaReader, timeout.Token);

		await Assert.That(alphaEvent1.GetProperty("type").GetString()).IsEqualTo("snapshot-changed");
		await Assert.That(alphaEvent1.GetProperty("affectsProjectSummary").GetBoolean()).IsTrue();
		await Assert.That(alphaEvent1.GetProperty("affectedEntityKinds").EnumerateArray().Select(e => e.GetString())).Contains("project");
		await Assert.That(alphaEvent1.TryGetProperty("projectId", out _)).IsFalse();

		await Assert.That(alphaEvent2.GetProperty("type").GetString()).IsEqualTo("snapshot-changed");
		await Assert.That(alphaEvent2.GetProperty("affectedEntityIds").EnumerateArray().Select(e => e.GetString())).Contains("proj-1");
		await Assert.That(alphaEvent2.TryGetProperty("projectId", out _)).IsFalse();

		await Assert.That(betaEvent.GetProperty("type").GetString()).IsEqualTo("snapshot-changed");
		await Assert.That(betaEvent.GetProperty("affectsProjectSummary").GetBoolean()).IsTrue();
	}

	[Test]
	public async Task Project_group_custom_icon_routes_upload_stream_validate_delete_broadcast_and_isolate_tenants()
	{
		var groupId = Guid.Parse("5a1f0f55-3b0e-4a39-9d1a-7d2c1c1d0077");
		var groupIdText = groupId.ToString("D");
		var icons = new Dictionary<(string Tenant, string GroupId), ProjectGroupCustomIcon>();
		var groups = new Dictionary<(string Tenant, string GroupId), ProjectGroupRecord>
		{
			[("tenant-alpha", groupIdText)] = SampleGroup(groupIdText, "Shipyard", ["proj-1"]),
		};

		var stores = new FakeStores();
		stores.ProjectGroups
			.On("GetCustomIconAsync", args =>
			{
				var key = ((string)args[0]!, (string)args[1]!);
				return icons.TryGetValue(key, out var icon) ? icon : null;
			})
			.On("SetCustomIconAsync", args =>
			{
				var key = ((string)args[0]!, (string)args[1]!);
				if (!groups.TryGetValue(key, out var existing))
				{
					throw new ProjectGroupException($"Project group \"{key.Item2}\" was not found.");
				}

				var validated = ProjectGroupContract.ValidateCustomIcon((string)args[2]!, (byte[])args[3]!);
				icons[key] = validated;
				var updated = existing with { CustomIconHash = validated.Hash, UpdatedAt = "2026-12-20T10:10:00.000Z" };
				groups[key] = updated;
				return updated;
			})
			.On("DeleteCustomIconAsync", args =>
			{
				var key = ((string)args[0]!, (string)args[1]!);
				if (!groups.TryGetValue(key, out var existing))
				{
					throw new ProjectGroupException($"Project group \"{key.Item2}\" was not found.");
				}

				var removed = icons.Remove(key);
				var updated = removed ? existing with { CustomIconHash = null, UpdatedAt = "2026-12-20T10:15:00.000Z" } : existing;
				groups[key] = updated;
				return new ProjectGroupCustomIconDeleteResult(updated, removed);
			});

		var auth = new TokenTenantAuthProvider(new Dictionary<string, ApiIdentity>(StringComparer.Ordinal)
		{
			["token-alpha"] = new("tenant-alpha", "user-alpha", null),
			["token-beta"] = new("tenant-beta", "user-beta", null),
		});

		await using var host = await TestApi.StartAsync(stores, auth: auth);
		using var alphaStream = new HttpClient { BaseAddress = host.Url, Timeout = Timeout.InfiniteTimeSpan };
		using var betaStream = new HttpClient { BaseAddress = host.Url, Timeout = Timeout.InfiniteTimeSpan };
		using var client = new HttpClient { BaseAddress = host.Url };
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

		var (alphaResponse, alphaReader) = await OpenEventsAsync(alphaStream, timeout.Token, bearerToken: "token-alpha");
		using var _alphaResponse = alphaResponse;
		using var _alphaReader = alphaReader;
		var (betaResponse, betaReader) = await OpenEventsAsync(betaStream, timeout.Token, bearerToken: "token-beta");
		using var _betaResponse = betaResponse;
		using var _betaReader = betaReader;

		// Before upload, GET returns 404.
		using (var missingGet = new HttpRequestMessage(HttpMethod.Get, $"/api/project-groups/{groupIdText}/icon"))
		{
			missingGet.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "token-alpha");
			using var resp = await client.SendAsync(missingGet, timeout.Token);
			await Assert.That(resp.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
		}

		// Reject SVG upload.
		using (var svgContent = new MultipartFormDataContent())
		{
			var fileContent = new ByteArrayContent(Encoding.UTF8.GetBytes("<svg></svg>"));
			fileContent.Headers.ContentType = new MediaTypeHeaderValue("image/svg+xml");
			svgContent.Add(fileContent, "file", "icon.svg");
			using var req = new HttpRequestMessage(HttpMethod.Post, $"/api/project-groups/{groupIdText}/icon") { Content = svgContent };
			req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "token-alpha");
			using var resp = await client.SendAsync(req, timeout.Token);
			await Assert.That(resp.StatusCode).IsEqualTo(HttpStatusCode.UnprocessableEntity);
			var err = JsonElement.Parse(await resp.Content.ReadAsStringAsync(timeout.Token));
			await Assert.That(err.GetProperty("error").GetString()).Contains("Unsupported custom icon format");
		}

		// Reject empty file.
		using (var emptyContent = new MultipartFormDataContent())
		{
			var fileContent = new ByteArrayContent([]);
			fileContent.Headers.ContentType = new MediaTypeHeaderValue("image/png");
			emptyContent.Add(fileContent, "file", "empty.png");
			using var req = new HttpRequestMessage(HttpMethod.Post, $"/api/project-groups/{groupIdText}/icon") { Content = emptyContent };
			req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "token-alpha");
			using var resp = await client.SendAsync(req, timeout.Token);
			await Assert.That(resp.StatusCode).IsEqualTo(HttpStatusCode.UnprocessableEntity);
			var err = JsonElement.Parse(await resp.Content.ReadAsStringAsync(timeout.Token));
			await Assert.That(err.GetProperty("error").GetString()).Contains("required");
		}

		// Reject > 1 MB file.
		using (var largeContent = new MultipartFormDataContent())
		{
			var fileContent = new ByteArrayContent(new byte[ProjectGroupContract.MaxCustomIconBytes + 1]);
			fileContent.Headers.ContentType = new MediaTypeHeaderValue("image/png");
			largeContent.Add(fileContent, "file", "big.png");
			using var req = new HttpRequestMessage(HttpMethod.Post, $"/api/project-groups/{groupIdText}/icon") { Content = largeContent };
			req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "token-alpha");
			using var resp = await client.SendAsync(req, timeout.Token);
			await Assert.That(resp.StatusCode).IsEqualTo(HttpStatusCode.RequestEntityTooLarge);
			var err = JsonElement.Parse(await resp.Content.ReadAsStringAsync(timeout.Token));
			await Assert.That(err.GetProperty("error").GetString()).Contains("1 MB");
		}

		// Upload valid PNG.
		byte[] pngBytes = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x05, 0x06];
		var expectedHash = ProjectGroupContract.ComputeCustomIconHash(pngBytes);
		using (var pngContent = new MultipartFormDataContent())
		{
			var fileContent = new ByteArrayContent(pngBytes);
			fileContent.Headers.ContentType = new MediaTypeHeaderValue("image/png");
			pngContent.Add(fileContent, "file", "shipyard.png");
			using var req = new HttpRequestMessage(HttpMethod.Post, $"/api/project-groups/{groupIdText}/icon") { Content = pngContent };
			req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "token-alpha");
			using var resp = await client.SendAsync(req, timeout.Token);
			await Assert.That(resp.StatusCode).IsEqualTo(HttpStatusCode.OK);
			var payload = JsonElement.Parse(await resp.Content.ReadAsStringAsync(timeout.Token));
			await Assert.That(payload.GetProperty("result").GetProperty("customIconHash").GetString()).IsEqualTo(expectedHash);
			await Assert.That(payload.GetProperty("event").GetProperty("type").GetString()).IsEqualTo("snapshot-changed");
		}

		var uploadEvent = await ReadEventDataAsync(alphaReader, timeout.Token);
		await Assert.That(uploadEvent.GetProperty("type").GetString()).IsEqualTo("snapshot-changed");
		await Assert.That(uploadEvent.GetProperty("affectsProjectSummary").GetBoolean()).IsTrue();
		await Assert.That(uploadEvent.TryGetProperty("projectId", out _)).IsFalse();

		// GET streams uploaded bytes with Content-Type and X-Content-Type-Options: nosniff.
		using (var getReq = new HttpRequestMessage(HttpMethod.Get, $"/api/project-groups/{groupIdText}/icon?v={expectedHash}"))
		{
			getReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "token-alpha");
			using var resp = await client.SendAsync(getReq, timeout.Token);
			await Assert.That(resp.StatusCode).IsEqualTo(HttpStatusCode.OK);
			await Assert.That(resp.Content.Headers.ContentType?.MediaType).IsEqualTo("image/png");
			await Assert.That(resp.Headers.GetValues("X-Content-Type-Options").Single()).IsEqualTo("nosniff");
			await Assert.That(resp.Headers.CacheControl?.Private).IsTrue();
			await Assert.That(await resp.Content.ReadAsByteArrayAsync(timeout.Token)).IsEquivalentTo(pngBytes);
		}

		// Tenant isolation: beta cannot read, upload, or delete alpha's group icon; ?tenant=other is also rejected.
		using (var otherTenantGet = new HttpRequestMessage(HttpMethod.Get, $"/api/project-groups/{groupIdText}/icon?tenant=other"))
		{
			otherTenantGet.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "token-alpha");
			using var resp = await client.SendAsync(otherTenantGet, timeout.Token);
			await Assert.That(resp.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
		}

		using (var betaGet = new HttpRequestMessage(HttpMethod.Get, $"/api/project-groups/{groupIdText}/icon"))
		{
			betaGet.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "token-beta");
			using var resp = await client.SendAsync(betaGet, timeout.Token);
			await Assert.That(resp.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
		}

		using (var betaUploadContent = new MultipartFormDataContent())
		{
			var fileContent = new ByteArrayContent(pngBytes);
			fileContent.Headers.ContentType = new MediaTypeHeaderValue("image/png");
			betaUploadContent.Add(fileContent, "file", "hijack.png");
			using var betaPost = new HttpRequestMessage(HttpMethod.Post, $"/api/project-groups/{groupIdText}/icon") { Content = betaUploadContent };
			betaPost.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "token-beta");
			using var resp = await client.SendAsync(betaPost, timeout.Token);
			await Assert.That(resp.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
		}

		using (var betaDelete = new HttpRequestMessage(HttpMethod.Delete, $"/api/project-groups/{groupIdText}/icon"))
		{
			betaDelete.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "token-beta");
			using var resp = await client.SendAsync(betaDelete, timeout.Token);
			await Assert.That(resp.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
		}

		// DELETE removes the custom icon, emits a live refresh event, and makes GET return 404.
		using (var deleteReq = new HttpRequestMessage(HttpMethod.Delete, $"/api/project-groups/{groupIdText}/icon"))
		{
			deleteReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "token-alpha");
			using var resp = await client.SendAsync(deleteReq, timeout.Token);
			await Assert.That(resp.StatusCode).IsEqualTo(HttpStatusCode.OK);
			var payload = JsonElement.Parse(await resp.Content.ReadAsStringAsync(timeout.Token));
			await Assert.That(payload.GetProperty("result").GetProperty("customIconHash").ValueKind).IsEqualTo(JsonValueKind.Null);
		}

		var deleteEvent = await ReadEventDataAsync(alphaReader, timeout.Token);
		await Assert.That(deleteEvent.GetProperty("type").GetString()).IsEqualTo("snapshot-changed");

		using (var afterDeleteGet = new HttpRequestMessage(HttpMethod.Get, $"/api/project-groups/{groupIdText}/icon"))
		{
			afterDeleteGet.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "token-alpha");
			using var resp = await client.SendAsync(afterDeleteGet, timeout.Token);
			await Assert.That(resp.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
		}
	}
}
