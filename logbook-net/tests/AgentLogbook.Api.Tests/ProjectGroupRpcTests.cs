using System.Text.Json;
using AgentLogbook.Api.Auth;
using AgentLogbook.Api.Rpc;
using AgentLogbook.Core.ProjectGroups;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Api.Tests;

/// <summary>
/// JSON-RPC tests for project group list, create, edit, delete, assign, and unassign methods,
/// including validation errors and role-based access enforcement.
/// </summary>
public class ProjectGroupRpcTests
{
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

	[Test]
	public async Task Project_group_crud_and_membership_methods_forward_tenant_and_normalized_inputs_to_store()
	{
		var stores = new FakeStores();
		stores.ProjectGroups
			.Returns("ListAsync", (IReadOnlyList<ProjectGroupRecord>)[SampleGroup()])
			.On("CreateAsync", args =>
			{
				var request = (CreateProjectGroupRequest)args[1]!;
				return new ProjectGroupRecord(
					"grp-created",
					request.Name,
					request.Description,
					request.Color ?? ProjectGroupContract.DefaultColor,
					request.Icon ?? ProjectGroupContract.DefaultIcon,
					request.SortOrder,
					[],
					"2026-12-20T10:00:00.000Z",
					"2026-12-20T10:00:00.000Z",
					ParentGroupId: request.ParentGroupId);
			})
			.On("EditAsync", args =>
			{
				var groupId = (string)args[1]!;
				var request = (EditProjectGroupRequest)args[2]!;
				return new ProjectGroupRecord(
					groupId,
					request.Name ?? "Shipyard",
					request.ClearDescription ? null : request.Description,
					request.Color ?? "teal",
					request.Icon ?? "anchor",
					request.SortOrder ?? 1,
					[],
					"2026-12-20T10:00:00.000Z",
					"2026-12-20T10:05:00.000Z",
					ParentGroupId: request.ClearParentGroup ? null : request.ParentGroupId);
			})
			.Returns("AssignProjectAsync", SampleGroup("grp-created", "Shipyard", ["proj-1"]))
			.Returns("UnassignProjectAsync", true)
			.Returns("DeleteAsync", true);

		await using var host = await TestApi.StartAsync(stores, "groups-user");

		var listed = await TestApi.ResultAsync(host, ProjectGroupRpc.ListMethod);
		await Assert.That(listed.GetArrayLength()).IsEqualTo(1);
		await Assert.That(listed[0].GetProperty("name").GetString()).IsEqualTo("Shipyard");
		await Assert.That(stores.ProjectGroups.Single("ListAsync").Arguments[0]).IsEqualTo("local-groups-user");

		var parentId = "11111111-1111-4111-8111-111111111111";
		var created = await TestApi.ResultAsync(host, ProjectGroupRpc.CreateMethod, new
		{
			name = "  Shipyard  ",
			description = "  Tools umbrella  ",
			color = " TEAL ",
			icon = " ANCHOR ",
			sortOrder = 2,
			parentGroupId = parentId,
		});
		await Assert.That(created.GetProperty("id").GetString()).IsEqualTo("grp-created");
		await Assert.That(created.GetProperty("name").GetString()).IsEqualTo("Shipyard");
		await Assert.That(created.GetProperty("color").GetString()).IsEqualTo("teal");
		await Assert.That(created.GetProperty("icon").GetString()).IsEqualTo("anchor");
		await Assert.That(created.GetProperty("sortOrder").GetInt32()).IsEqualTo(2);
		await Assert.That(created.GetProperty("parentGroupId").GetString()).IsEqualTo(parentId);

		var edited = await TestApi.ResultAsync(host, ProjectGroupRpc.EditMethod, new
		{
			groupId = "grp-created",
			name = "  Core Shipyard  ",
			clearDescription = true,
			clearParentGroup = true,
			color = "blue",
			icon = "ship",
			sortOrder = 5,
		});
		await Assert.That(edited.GetProperty("name").GetString()).IsEqualTo("Core Shipyard");
		await Assert.That(edited.GetProperty("description").ValueKind).IsEqualTo(JsonValueKind.Null);
		await Assert.That(edited.GetProperty("parentGroupId").ValueKind).IsEqualTo(JsonValueKind.Null);
		await Assert.That(edited.GetProperty("sortOrder").GetInt32()).IsEqualTo(5);

		var assigned = await TestApi.ResultAsync(host, ProjectGroupRpc.AssignMethod, new
		{
			groupId = "grp-created",
			projectId = "proj-1",
		});
		await Assert.That(assigned.GetProperty("projectIds")[0].GetString()).IsEqualTo("proj-1");
		var assignCall = stores.ProjectGroups.Single("AssignProjectAsync").Arguments;
		await Assert.That(assignCall[0]).IsEqualTo("local-groups-user");
		await Assert.That(assignCall[1]).IsEqualTo("grp-created");
		await Assert.That(assignCall[2]).IsEqualTo("proj-1");

		var unassigned = await TestApi.ResultAsync(host, ProjectGroupRpc.UnassignMethod, new { projectId = "proj-1" });
		await Assert.That(unassigned.GetProperty("projectId").GetString()).IsEqualTo("proj-1");
		await Assert.That(unassigned.GetProperty("removed").GetBoolean()).IsTrue();

		var deleted = await TestApi.ResultAsync(host, ProjectGroupRpc.DeleteMethod, new { groupId = "grp-created" });
		await Assert.That(deleted.GetProperty("groupId").GetString()).IsEqualTo("grp-created");
		await Assert.That(deleted.GetProperty("removed").GetBoolean()).IsTrue();
	}

	[Test]
	public async Task Project_group_rpc_methods_reject_invalid_inputs_with_clear_validation_errors()
	{
		var stores = new FakeStores();
		await using var host = await TestApi.StartAsync(stores, "groups-user");

		var blankName = (await TestApi.CallAsync(host, ProjectGroupRpc.CreateMethod, new { name = "   " })).GetProperty("error");
		var badIcon = (await TestApi.CallAsync(host, ProjectGroupRpc.CreateMethod, new { name = "Shipyard", icon = "not-an-icon" })).GetProperty("error");
		var badColor = (await TestApi.CallAsync(host, ProjectGroupRpc.CreateMethod, new { name = "Shipyard", color = "neon-magenta" })).GetProperty("error");
		var missingEditId = (await TestApi.CallAsync(host, ProjectGroupRpc.EditMethod, new { name = "Shipyard" })).GetProperty("error");
		var missingDeleteId = (await TestApi.CallAsync(host, ProjectGroupRpc.DeleteMethod, new { groupId = "" })).GetProperty("error");
		var missingAssignProject = (await TestApi.CallAsync(host, ProjectGroupRpc.AssignMethod, new { groupId = "grp-1" })).GetProperty("error");
		var missingUnassignProject = (await TestApi.CallAsync(host, ProjectGroupRpc.UnassignMethod, new { })).GetProperty("error");
		var badParentId = (await TestApi.CallAsync(host, ProjectGroupRpc.CreateMethod, new { name = "Shipyard", parentGroupId = "not-a-uuid" })).GetProperty("error");
		var conflictingParentEdit = (await TestApi.CallAsync(host, ProjectGroupRpc.EditMethod, new
		{
			groupId = "grp-1",
			parentGroupId = "11111111-1111-4111-8111-111111111111",
			clearParentGroup = true,
		})).GetProperty("error");

		await Assert.That(blankName.GetProperty("message").GetString()).Contains("Project group name is required.");
		await Assert.That(badIcon.GetProperty("message").GetString()).Contains("Unsupported project group icon");
		await Assert.That(badColor.GetProperty("message").GetString()).Contains("Unsupported project group color");
		await Assert.That(missingEditId.GetProperty("message").GetString()).Contains("Project group ID is required.");
		await Assert.That(missingDeleteId.GetProperty("message").GetString()).Contains("Project group ID is required.");
		await Assert.That(missingAssignProject.GetProperty("message").GetString()).Contains("Project identity is required.");
		await Assert.That(missingUnassignProject.GetProperty("message").GetString()).Contains("Project identity is required.");
		await Assert.That(badParentId.GetProperty("message").GetString()).Contains("is not a valid UUID");
		await Assert.That(conflictingParentEdit.GetProperty("message").GetString()).Contains("Cannot set both parentGroupId and clearParentGroup");
		await Assert.That(stores.ProjectGroups.Calls).IsEmpty();
	}

	[Test]
	public async Task Project_group_list_requires_read_and_mutations_require_write_access()
	{
		var reader = new ApiIdentity("t", "u", Role: AgentLogbook.Storage.ControlDatabase.TenantRole.Reader);
		var writer = new ApiIdentity("t", "u", Role: AgentLogbook.Storage.ControlDatabase.TenantRole.Writer);

		RpcMethodAccess.Require(reader, ProjectGroupRpc.ListMethod);
		foreach (var method in new[]
		{
			ProjectGroupRpc.CreateMethod,
			ProjectGroupRpc.EditMethod,
			ProjectGroupRpc.DeleteMethod,
			ProjectGroupRpc.AssignMethod,
			ProjectGroupRpc.UnassignMethod,
		})
		{
			await Assert.That(() => RpcMethodAccess.Require(reader, method)).Throws<RpcAccessDeniedException>();
			RpcMethodAccess.Require(writer, method);
		}
	}
}
