using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage;
using AgentLogbook.Storage.Postgres.Workspaces;
using Npgsql;

namespace AgentLogbook.Storage.Postgres;

/// <summary>Runs the PostgreSQL implementation of <see cref="IWorkspaceInitializer"/> on one data source.</summary>
public sealed class PostgresWorkspaceInitializer(NpgsqlDataSource dataSource) : IWorkspaceInitializer
{
	public Task<InitializedWorkspace> InitializeAsync(string tenantId, string? projectIdentity, CancellationToken cancellationToken) =>
		WorkspaceInitializer.InitializeAsync(dataSource, tenantId, projectIdentity, cancellationToken);

	public Task<InitializedWorkspace> CreateProjectAsync(string tenantId, string projectIdentity, CancellationToken cancellationToken) =>
		WorkspaceInitializer.CreateProjectAsync(dataSource, tenantId, projectIdentity, cancellationToken);
}
