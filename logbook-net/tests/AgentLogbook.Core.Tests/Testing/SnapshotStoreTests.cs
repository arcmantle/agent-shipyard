using AgentLogbook.Testing;

namespace AgentLogbook.Core.Tests.Testing;

public class SnapshotStoreTests
{
	private static string NewDirectory() => Path.Combine(Directory.CreateTempSubdirectory("snapshots-").FullName, "Snapshots");

	private static string Verified(string directory, string extension = "txt") => Path.Combine(directory, $"T.M.verified.{extension}");

	private static string Received(string directory, string extension = "txt") => Path.Combine(directory, $"T.M.received.{extension}");

	[Test]
	public async Task A_missing_verified_file_fails_and_leaves_the_received_file()
	{
		var directory = NewDirectory();

		var failure = Assert.Throws<SnapshotMismatchException>(() => new SnapshotStore(directory, update: false).VerifyText("a", "T", "M"));

		await Assert.That(failure.Message).Contains("No verified snapshot exists");
		await Assert.That(File.Exists(Verified(directory))).IsFalse();
		await Assert.That(File.ReadAllText(Received(directory))).IsEqualTo("a\n");
	}

	[Test]
	public async Task The_same_output_passes_and_removes_an_old_received_file()
	{
		var directory = NewDirectory();
		var store = new SnapshotStore(directory, update: false);
		new SnapshotStore(directory, update: true).VerifyText("a\nb", "T", "M");
		File.WriteAllText(Received(directory), "stale");

		store.VerifyText("a\r\nb\r\n\r\n", "T", "M");

		await Assert.That(File.Exists(Received(directory))).IsFalse();
	}

	[Test]
	public async Task A_difference_fails_names_the_first_changed_line_and_keeps_the_verified_file()
	{
		var directory = NewDirectory();
		new SnapshotStore(directory, update: true).VerifyText("one\ntwo\nthree", "T", "M");

		var failure = Assert.Throws<SnapshotMismatchException>(() => new SnapshotStore(directory, update: false).VerifyText("one\n2\nthree", "T", "M"));

		await Assert.That(failure.Message).Contains("First difference at line 2").And.Contains("verified: two").And.Contains("received: 2");
		await Assert.That(File.ReadAllText(Verified(directory))).IsEqualTo("one\ntwo\nthree\n");
		await Assert.That(File.ReadAllText(Received(directory))).IsEqualTo("one\n2\nthree\n");
	}

	[Test]
	public async Task Update_mode_writes_the_verified_file_and_passes()
	{
		var directory = NewDirectory();

		new SnapshotStore(directory, update: true).VerifyText("new", "T", "M");

		await Assert.That(File.ReadAllText(Verified(directory))).IsEqualTo("new\n");
		await Assert.That(File.Exists(Received(directory))).IsFalse();
	}

	[Test]
	[Arguments("1", null, null, true)]
	[Arguments("1", "true", null, false)]
	[Arguments("1", null, "true", false)]
	[Arguments("0", null, null, false)]
	[Arguments(null, null, null, false)]
	public async Task Only_a_local_run_with_update_snapshots_set_accepts_new_output(string? update, string? ci, string? githubActions, bool expected)
	{
		var variables = new Dictionary<string, string?> { ["UPDATE_SNAPSHOTS"] = update, ["CI"] = ci, ["GITHUB_ACTIONS"] = githubActions };

		await Assert.That(SnapshotStore.AcceptsUpdates(name => variables.GetValueOrDefault(name))).IsEqualTo(expected);
	}

	[Test]
	public async Task Json_compares_the_document_and_keeps_null_absent_and_array_order_visible()
	{
		var directory = NewDirectory();
		new SnapshotStore(directory, update: true).VerifyJson("""{"a":null,"b":[2,1]}""", "T", "M");
		var store = new SnapshotStore(directory, update: false);

		store.VerifyJson("""{ "a": null, "b": [2, 1] }""", "T", "M");
		Assert.Throws<SnapshotMismatchException>(() => store.VerifyJson("""{"b":[2,1]}""", "T", "M"));
		Assert.Throws<SnapshotMismatchException>(() => store.VerifyJson("""{"a":null,"b":[1,2]}""", "T", "M"));
		Assert.Throws<SnapshotMismatchException>(() => store.VerifyJson("""{"b":[2,1],"a":null}""", "T", "M"));

		await Assert.That(File.ReadAllText(Verified(directory, "json"))).IsEqualTo("{\n  \"a\": null,\n  \"b\": [\n    2,\n    1\n  ]\n}\n");
	}

	[Test]
	public async Task A_scrubber_changes_only_what_it_matches_before_the_comparison()
	{
		var directory = NewDirectory();
		var scrub = Snapshot.Replace(@"\d{4,5}", "<port>");
		new SnapshotStore(directory, update: true).VerifyText("port 51234 of 3", "T", "M", scrub: scrub);

		new SnapshotStore(directory, update: false).VerifyText("port 40000 of 3", "T", "M", scrub: scrub);

		await Assert.That(File.ReadAllText(Verified(directory))).IsEqualTo("port <port> of 3\n");
		Assert.Throws<SnapshotMismatchException>(() => new SnapshotStore(directory, update: false).VerifyText("port 40000 of 4", "T", "M", scrub: scrub));
	}

	[Test]
	public async Task A_name_separates_two_snapshots_of_one_test()
	{
		var directory = NewDirectory();
		var store = new SnapshotStore(directory, update: true);

		store.VerifyText("first", "T", "M", name: "first");
		store.VerifyText("second", "T", "M", name: "second");

		await Assert.That(Directory.GetFiles(directory).Select(file => Path.GetFileName(file)!)).IsEquivalentTo(["T.M.first.verified.txt", "T.M.second.verified.txt"]);
	}

	[Test]
	public async Task Generated_values_get_numbered_placeholders_that_keep_equal_values_equal()
	{
		var text = """
			{"id":"3f2c9a7e-1b4d-4c8e-9a0f-5d6e7f8a9b0c","parent":"3f2c9a7e-1b4d-4c8e-9a0f-5d6e7f8a9b0c","other":"11111111-2222-3333-4444-555555555555",
			"ref":"ISS_0HXGCVSX7X8228ZD0ZV7G4TTXX","short":"ISS_N32ZZS","at":"2026-11-22T08:29:03.522Z","revision":1}
			""";

		var scrubbed = Snapshot.GeneratedValues(text);

		await Assert.That(scrubbed).Contains("\"id\":\"<guid-1>\"").And.Contains("\"parent\":\"<guid-1>\"").And.Contains("\"other\":\"<guid-2>\"");
		await Assert.That(scrubbed).Contains("\"ref\":\"<reference-1>\"").And.Contains("\"short\":\"<short-reference-1>\"");
		await Assert.That(scrubbed).Contains("\"at\":\"<timestamp-1>\"").And.Contains("\"revision\":1");
	}

	[Test]
	public async Task A_snapshot_file_that_is_used_twice_in_one_run_is_refused_until_the_calls_have_names()
	{
		var names = new SnapshotNames();

		names.Claim("T", "M", name: null);
		names.Claim("T", "M", name: "first");
		names.Claim("T", "M", name: "second");
		names.Claim("T", "Other", name: null);

		var failure = Assert.Throws<SnapshotMismatchException>(() => names.Claim("T", "M", name: null));
		await Assert.That(failure.Message).Contains("'T.M' is used twice").And.Contains("[Arguments]");
		Assert.Throws<SnapshotMismatchException>(() => names.Claim("T", "M", name: "first"));
	}
}
