using System.Runtime.InteropServices;
using AgentWayfinder.Core.Storage;
using SQLitePCL;

namespace AgentWayfinder.Storage.Sqlite.Infrastructure;

internal static class SqliteNative
{
	private static readonly Lock InitLock = new();
	private static bool _initialized;

	internal static void EnsureInitialized()
	{
		if (_initialized)
		{
			return;
		}
		lock (InitLock)
		{
			if (_initialized)
			{
				return;
			}
			Batteries_V2.Init();
			_initialized = true;
		}
	}

	internal static sqlite3 Open(string path, int flags)
	{
		EnsureInitialized();
		var rc = raw.sqlite3_open_v2(path, out var db, flags, vfs: null);
		if (rc != raw.SQLITE_OK)
		{
			var message = db is not null ? raw.sqlite3_errmsg(db).utf8_to_string() : $"error code {rc}";
			db?.Dispose();
			throw new StorageException(StorageErrorCode.Unknown, $"open SQLite database \"{path}\": {message}");
		}
		return db;
	}

	internal static void Exec(sqlite3 db, string sql)
	{
		var rc = raw.sqlite3_exec(db, sql);
		if (rc != raw.SQLITE_OK)
		{
			var message = raw.sqlite3_errmsg(db).utf8_to_string();
			throw new StorageException(StorageErrorCode.Unknown, $"SQLite exec failed ({rc}): {message}");
		}
	}

	internal static sqlite3_stmt Prepare(sqlite3 db, string sql)
	{
		var rc = raw.sqlite3_prepare_v2(db, sql, out var stmt);
		if (rc != raw.SQLITE_OK)
		{
			var message = raw.sqlite3_errmsg(db).utf8_to_string();
			throw new StorageException(StorageErrorCode.Unknown, $"SQLite prepare failed ({rc}): {message}");
		}
		return stmt;
	}

	internal static void BindText(sqlite3 db, sqlite3_stmt stmt, int index, string value)
	{
		var rc = raw.sqlite3_bind_text(stmt, index, value);
		CheckOk(db, rc, "bind text");
	}

	internal static void BindInt(sqlite3 db, sqlite3_stmt stmt, int index, int value)
	{
		var rc = raw.sqlite3_bind_int(stmt, index, value);
		CheckOk(db, rc, "bind int");
	}

	internal static void BindInt64(sqlite3 db, sqlite3_stmt stmt, int index, long value)
	{
		var rc = raw.sqlite3_bind_int64(stmt, index, value);
		CheckOk(db, rc, "bind int64");
	}

	internal static void BindDouble(sqlite3 db, sqlite3_stmt stmt, int index, double value)
	{
		var rc = raw.sqlite3_bind_double(stmt, index, value);
		CheckOk(db, rc, "bind double");
	}

	internal static void BindBlob(sqlite3 db, sqlite3_stmt stmt, int index, ReadOnlySpan<byte> value)
	{
		var rc = raw.sqlite3_bind_blob(stmt, index, value);
		CheckOk(db, rc, "bind blob");
	}

	internal static void BindNull(sqlite3 db, sqlite3_stmt stmt, int index)
	{
		var rc = raw.sqlite3_bind_null(stmt, index);
		CheckOk(db, rc, "bind null");
	}

	internal static bool StepRow(sqlite3 db, sqlite3_stmt stmt)
	{
		var rc = raw.sqlite3_step(stmt);
		if (rc == raw.SQLITE_ROW)
		{
			return true;
		}
		if (rc == raw.SQLITE_DONE)
		{
			return false;
		}
		var message = raw.sqlite3_errmsg(db).utf8_to_string();
		throw new StorageException(StorageErrorCode.Unknown, $"SQLite step failed ({rc}): {message}");
	}

	internal static void StepDone(sqlite3 db, sqlite3_stmt stmt)
	{
		var rc = raw.sqlite3_step(stmt);
		if (rc != raw.SQLITE_DONE)
		{
			var message = raw.sqlite3_errmsg(db).utf8_to_string();
			throw new StorageException(StorageErrorCode.Unknown, $"SQLite step failed ({rc}): {message}");
		}
	}

	internal static void ResetAndClear(sqlite3_stmt stmt)
	{
		_ = raw.sqlite3_reset(stmt);
		_ = raw.sqlite3_clear_bindings(stmt);
	}

	internal static string GetText(sqlite3_stmt stmt, int column) =>
		raw.sqlite3_column_text(stmt, column).utf8_to_string() ?? string.Empty;

	internal static int GetInt(sqlite3_stmt stmt, int column) =>
		raw.sqlite3_column_int(stmt, column);

	internal static long GetInt64(sqlite3_stmt stmt, int column) =>
		raw.sqlite3_column_int64(stmt, column);

	internal static double GetDouble(sqlite3_stmt stmt, int column) =>
		raw.sqlite3_column_double(stmt, column);

	internal static bool IsNull(sqlite3_stmt stmt, int column) =>
		raw.sqlite3_column_type(stmt, column) == raw.SQLITE_NULL;

	internal static long QueryInt64(sqlite3 db, string sql)
	{
		using var stmt = Prepare(db, sql);
		return StepRow(db, stmt) ? GetInt64(stmt, 0) : 0;
	}

	internal static string QueryText(sqlite3 db, string sql)
	{
		using var stmt = Prepare(db, sql);
		return StepRow(db, stmt) ? GetText(stmt, 0) : string.Empty;
	}

	internal static bool TryLoadSqliteVec(sqlite3 db)
	{
		var path = ResolveSqliteVecPath();
		if (path is null)
		{
			return false;
		}

		var enableRc = raw.sqlite3_enable_load_extension(db, 1);
		if (enableRc != raw.SQLITE_OK)
		{
			return false;
		}

		try
		{
			var loadRc = raw.sqlite3_load_extension(
				db,
				utf8z.FromString(path),
				utf8z.FromString("sqlite3_vec_init"),
				out _);
			return loadRc == raw.SQLITE_OK;
		}
		finally
		{
			_ = raw.sqlite3_enable_load_extension(db, 0);
		}
	}

	internal static string? ResolveSqliteVecPath()
	{
		var fileName = GetSqliteVecFileName();
		if (fileName is null)
		{
			return null;
		}

		var baseCandidate = Path.Combine(AppContext.BaseDirectory, fileName);
		if (File.Exists(baseCandidate))
		{
			return baseCandidate;
		}

		var processPath = Environment.ProcessPath;
		if (!string.IsNullOrEmpty(processPath))
		{
			var processDir = Path.GetDirectoryName(processPath);
			if (!string.IsNullOrEmpty(processDir))
			{
				var processCandidate = Path.Combine(processDir, fileName);
				if (File.Exists(processCandidate))
				{
					return processCandidate;
				}
			}
		}

		var current = new DirectoryInfo(AppContext.BaseDirectory);
		for (var depth = 0; depth < 8 && current is not null; depth++)
		{
			var nativeCandidate = Path.Combine(current.FullName, "native", "sqlite", "build", fileName);
			if (File.Exists(nativeCandidate))
			{
				return nativeCandidate;
			}
			current = current.Parent;
		}

		return null;
	}

	private static string? GetSqliteVecFileName()
	{
		if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
		{
			return "vec0.dylib";
		}
		if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
		{
			return "vec0.so";
		}
		if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
		{
			return "vec0.dll";
		}
		return null;
	}

	private static void CheckOk(sqlite3 db, int rc, string operation)
	{
		if (rc != raw.SQLITE_OK)
		{
			var message = raw.sqlite3_errmsg(db).utf8_to_string();
			throw new StorageException(StorageErrorCode.Unknown, $"SQLite {operation} failed ({rc}): {message}");
		}
	}
}
