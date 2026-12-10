using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Npgsql;

namespace AgentLogbook.Storage.Postgres.Synchronize;

/// <summary>The record kinds that history diagnostics measure.</summary>
public enum HistoryRecordKind
{
	Entity,
	Context,
	ContextTerm,
}

/// <summary>
/// The deepest successful reconstruction of a history per tenant during the life of the process. It is a cache in memory and not a
/// database write, so an ordinary read does not change it and a restart resets it. A restore counts the distance from the head that the
/// caller saw, without the head that the restore appends.
/// </summary>
public static class HistoryMaterializationDepths
{
	private static readonly ConditionalWeakTable<NpgsqlDataSource, ConcurrentDictionary<string, int[]>> ByDataSource = new();

	/// <summary>Records one reconstruction. The depth is the head revision minus the target revision.</summary>
	public static void Record(NpgsqlDataSource dataSource, string tenantId, HistoryRecordKind kind, int headRevision, int targetRevision)
	{
		var depths = DepthsOf(dataSource, tenantId);
		var depth = headRevision - targetRevision;
		lock (depths)
		{
			depths[(int)kind] = Math.Max(depths[(int)kind], depth);
		}
	}

	/// <summary>Forgets the depths of a tenant.</summary>
	public static void Reset(NpgsqlDataSource dataSource, string tenantId)
	{
		var depths = DepthsOf(dataSource, tenantId);
		lock (depths)
		{
			Array.Clear(depths);
		}
	}

	/// <summary>The deepest reconstruction of each kind.</summary>
	public static (int Entity, int Context, int ContextTerm) Get(NpgsqlDataSource dataSource, string tenantId)
	{
		var depths = DepthsOf(dataSource, tenantId);
		lock (depths)
		{
			return (depths[(int)HistoryRecordKind.Entity], depths[(int)HistoryRecordKind.Context], depths[(int)HistoryRecordKind.ContextTerm]);
		}
	}

	private static int[] DepthsOf(NpgsqlDataSource dataSource, string tenantId) =>
		ByDataSource.GetOrCreateValue(dataSource).GetOrAdd(tenantId, _ => new int[3]);
}
