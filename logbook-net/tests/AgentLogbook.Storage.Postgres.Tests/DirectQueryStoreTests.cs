using Npgsql;

namespace AgentLogbook.Storage.Postgres.Tests;

public class DirectQueryStoreTests
{
	// The store runs on a superuser data source, so only the read-only transaction can stop a write.
	private static async Task<(PostgresDirectQueryStore Store, NpgsqlDataSource Source)> StartAsync()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		var source = database.Admin();
		return (new PostgresDirectQueryStore(source), source);
	}

	private static Dictionary<string, object?> AsMap(DirectQueryRow row) =>
		row.Columns.ToDictionary(column => column.Key, column => column.Value);

	[Test]
	public async Task A_statement_returns_the_rows_with_column_names_and_typed_values()
	{
		var (store, source) = await StartAsync();
		await using var _ = source;

		var rows = await store.RunAsync("SELECT 1 AS one, 'a' AS text, NULL::int AS nothing, true AS flag, 2.5::float8 AS number");

		await Assert.That(rows.Count).IsEqualTo(1);
		await Assert.That(string.Join(",", rows[0].Columns.Select(column => column.Key))).IsEqualTo("one,text,nothing,flag,number");
		var row = AsMap(rows[0]);
		await Assert.That(row["one"]).IsEqualTo(1);
		await Assert.That(row["text"]).IsEqualTo("a");
		await Assert.That(row["nothing"]).IsNull();
		await Assert.That((bool)row["flag"]!).IsTrue();
		await Assert.That(row["number"]).IsEqualTo(2.5);
	}

	[Test]
	public async Task A_statement_without_rows_returns_no_rows()
	{
		var (store, source) = await StartAsync();
		await using var _ = source;

		var rows = await store.RunAsync("SELECT 1 WHERE false");

		await Assert.That(rows.Count).IsEqualTo(0);
	}

	[Test]
	public async Task A_failing_statement_throws_with_the_SQL_state()
	{
		var (store, source) = await StartAsync();
		await using var _ = source;

		var failure = await Assert.ThrowsAsync<DirectQueryException>(() => store.RunAsync("SELECT * FROM table_that_does_not_exist"));

		await Assert.That(failure!.SqlState).IsEqualTo("42P01");
		await Assert.That(failure.Message).Contains("table_that_does_not_exist");
	}

	[Test]
	public async Task A_result_with_the_most_rows_is_returned_and_one_more_row_is_refused()
	{
		var (store, source) = await StartAsync();
		await using var _ = source;

		var atLimit = await store.RunAsync($"SELECT generate_series(1, {IDirectQueryStore.MaxRows}) AS n");
		var failure = await Assert.ThrowsAsync<DirectQueryException>(() => store.RunAsync($"SELECT generate_series(1, {IDirectQueryStore.MaxRows + 1}) AS n"));

		await Assert.That(atLimit.Count).IsEqualTo(IDirectQueryStore.MaxRows);
		await Assert.That(failure!.Message).Contains("LIMIT");
		await Assert.That(failure.SqlState).IsNull();
	}

	[Test]
	public async Task Duplicate_column_names_are_refused()
	{
		var (store, source) = await StartAsync();
		await using var _ = source;

		var failure = await Assert.ThrowsAsync<DirectQueryException>(() => store.RunAsync("SELECT 1 AS a, 2 AS a"));

		await Assert.That(failure!.Message).Contains("duplicate");
	}

	[Test]
	public async Task Database_value_types_return_as_driver_values()
	{
		var (store, source) = await StartAsync();
		await using var _ = source;

		var rows = await store.RunAsync("SELECT '1.2.3.4'::inet AS address, '2026-01-02T03:04:05Z'::timestamptz AS moment, '{\"a\":1}'::jsonb AS doc, 'b0b0b0b0-0000-4000-8000-000000000001'::uuid AS id");

		var row = AsMap(rows[0]);
		await Assert.That(row["address"]).IsNotNull();
		await Assert.That(row["moment"]).IsEqualTo(new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc));
		await Assert.That(row["doc"]).IsEqualTo("""{"a": 1}""");
		await Assert.That(row["id"]).IsEqualTo(Guid.Parse("b0b0b0b0-0000-4000-8000-000000000001"));
	}

	[Test]
	public async Task A_token_that_the_caller_cancels_stops_the_statement_with_a_cancellation_not_a_failure()
	{
		var (store, source) = await StartAsync();
		await using var _ = source;
		using var cancellation = new CancellationTokenSource();
		await cancellation.CancelAsync();

		await Assert.ThrowsAsync<OperationCanceledException>(() => store.RunAsync("SELECT pg_sleep(5)", cancellation.Token));
	}

	[Test]
	[Arguments("CREATE TABLE direct_query_write (id int)")]
	[Arguments("COMMIT; CREATE TABLE direct_query_escape (id int)")]
	[Arguments("SELECT 1; CREATE TABLE direct_query_escape (id int)")]
	[Arguments("SET TRANSACTION READ WRITE; CREATE TABLE direct_query_escape (id int)")]
	public async Task A_statement_cannot_change_the_database(string statement)
	{
		var (store, source) = await StartAsync();
		await using var _ = source;

		await Assert.ThrowsAsync<DirectQueryException>(() => store.RunAsync(statement));

		var tables = await store.RunAsync("SELECT count(*)::int AS n FROM pg_tables WHERE tablename LIKE 'direct_query_%'");
		await Assert.That(AsMap(tables[0])["n"]).IsEqualTo(0);
	}
}
