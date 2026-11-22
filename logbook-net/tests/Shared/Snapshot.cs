using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AgentLogbook.Testing;

/// <summary>
/// Compares structured test output with a committed snapshot. The snapshot of a test is
/// <c>Snapshots/&lt;TestClass&gt;.&lt;TestMethod&gt;[.&lt;name&gt;].verified.&lt;extension&gt;</c> in the test project.
/// A difference writes the actual output next to it as <c>*.received.*</c> and fails the test.
/// A reviewer moves the received file over the verified file only when the new output is intended.
/// </summary>
internal sealed class SnapshotStore
{
	private readonly bool update;

	public SnapshotStore(string directory, bool update)
	{
		Directory = directory;
		this.update = update;
	}

	/// <summary>The folder of the verified snapshots of this store.</summary>
	public string Directory { get; }

	private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, NewLine = "\n" };

	/// <summary>The store of the running test project. Set <c>UPDATE_SNAPSHOTS=1</c> to accept new output locally; CI never accepts it.</summary>
	public static SnapshotStore Default { get; } = new(FindDirectory(), AcceptsUpdates(Environment.GetEnvironmentVariable));

	public static bool AcceptsUpdates(Func<string, string?> environment) =>
		environment("UPDATE_SNAPSHOTS") == "1" && string.IsNullOrEmpty(environment("CI")) && string.IsNullOrEmpty(environment("GITHUB_ACTIONS"));

	/// <summary>Compares text. Line endings are normalized to <c>\n</c>, and the text ends with exactly one line ending.</summary>
	public void VerifyText(string text, string testClass, string testMethod, string? name = null, string extension = "txt", Func<string, string>? scrub = null)
	{
		var actual = Normalize(scrub is null ? text : scrub(text));
		var stem = Path.Combine(Directory, name is null ? $"{testClass}.{testMethod}" : $"{testClass}.{testMethod}.{name}");
		var verifiedPath = $"{stem}.verified.{extension}";
		var receivedPath = $"{stem}.received.{extension}";

		if (File.Exists(verifiedPath) && Normalize(File.ReadAllText(verifiedPath)) == actual)
		{
			File.Delete(receivedPath);
			return;
		}

		System.IO.Directory.CreateDirectory(Directory);
		if (update)
		{
			File.WriteAllText(verifiedPath, actual, new UTF8Encoding(false));
			File.Delete(receivedPath);
			return;
		}

		File.WriteAllText(receivedPath, actual, new UTF8Encoding(false));
		var reason = File.Exists(verifiedPath)
			? $"The output differs from the verified snapshot.\n{FirstDifference(Normalize(File.ReadAllText(verifiedPath)), actual)}"
			: "No verified snapshot exists for this test.";
		throw new SnapshotMismatchException($"{reason}\nVerified: {verifiedPath}\nReceived: {receivedPath}\nReview the received file. If the new output is intended, move it over the verified file.");
	}

	/// <summary>
	/// Compares JSON as an indented document. Only white space changes: key order, array order, null values, and absent keys stay as the producer wrote them.
	/// </summary>
	public void VerifyJson(string json, string testClass, string testMethod, string? name = null, Func<string, string>? scrub = null) =>
		VerifyText(JsonSerializer.Serialize(JsonNode.Parse(json), Indented), testClass, testMethod, name, "json", scrub);

	private static string Normalize(string text) => text.ReplaceLineEndings("\n").TrimEnd('\n') + "\n";

	private static string FirstDifference(string verified, string actual)
	{
		var expectedLines = verified.Split('\n');
		var actualLines = actual.Split('\n');
		for (var index = 0; index < Math.Max(expectedLines.Length, actualLines.Length); index++)
		{
			var expected = index < expectedLines.Length ? expectedLines[index] : "<end of file>";
			var received = index < actualLines.Length ? actualLines[index] : "<end of file>";
			if (expected != received)
			{
				return $"First difference at line {index + 1}:\n  verified: {expected}\n  received: {received}";
			}
		}

		return "The line endings differ.";
	}

	private static string FindDirectory()
	{
		var project = $"{typeof(SnapshotStore).Assembly.GetName().Name}.csproj";
		for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
		{
			if (File.Exists(Path.Combine(directory.FullName, project)))
			{
				return Path.Combine(directory.FullName, "Snapshots");
			}
		}

		throw new InvalidOperationException($"No {project} above {AppContext.BaseDirectory}; snapshots live in the test project folder.");
	}
}

/// <summary>
/// Tracks which snapshot files a test run has used. Two comparisons that use the same file are a mistake:
/// a test with <c>[Arguments]</c>, or two calls in one test, must pass the <c>name</c> parameter.
/// </summary>
internal sealed class SnapshotNames
{
	private readonly HashSet<string> claimed = new(StringComparer.Ordinal);

	public void Claim(string testClass, string testMethod, string? name)
	{
		var key = name is null ? $"{testClass}.{testMethod}" : $"{testClass}.{testMethod}.{name}";
		lock (claimed)
		{
			if (!claimed.Add(key))
			{
				throw new SnapshotMismatchException($"The snapshot '{key}' is used twice in one run. Pass a distinct name for each comparison, for example one name for each [Arguments] case.");
			}
		}
	}
}

internal sealed class SnapshotMismatchException(string message) : Exception(message);

/// <summary>Calls with the name of the calling test: <c>Snapshot.Json(output);</c> inside a test method.</summary>
internal static class Snapshot
{
	private static readonly SnapshotNames Names = new();

	public static void Json(string json, string? name = null, Func<string, string>? scrub = null,
		[CallerFilePath] string file = "", [CallerMemberName] string method = "") =>
		Verify(file, method, name, (store, testClass) => store.VerifyJson(json, testClass, method, name, scrub));

	public static void Text(string text, string? name = null, string extension = "txt", Func<string, string>? scrub = null,
		[CallerFilePath] string file = "", [CallerMemberName] string method = "") =>
		Verify(file, method, name, (store, testClass) => store.VerifyText(text, testClass, method, name, extension, scrub));

	private static void Verify(string file, string method, string? name, Action<SnapshotStore, string> compare)
	{
		var testClass = Path.GetFileNameWithoutExtension(file);
		Names.Claim(testClass, method, name);
		compare(SnapshotStore.Default, testClass);
	}

	/// <summary>A scrubber that replaces every match of a pattern. Use it only for volatile values such as ports, process IDs, and generated IDs.</summary>
	public static Func<string, string> Replace(string pattern, string placeholder) => text => Regex.Replace(text, pattern, placeholder);

	/// <summary>
	/// A scrubber that replaces each distinct match with a numbered placeholder, <c>&lt;label-1&gt;</c>, <c>&lt;label-2&gt;</c>, in order of first appearance.
	/// Two equal values keep one placeholder, so the snapshot still shows which generated values are the same.
	/// </summary>
	public static Func<string, string> Numbered(string pattern, string label) => text =>
	{
		var numbers = new Dictionary<string, int>(StringComparer.Ordinal);
		return Regex.Replace(text, pattern, match =>
		{
			if (!numbers.TryGetValue(match.Value, out var number))
			{
				number = numbers.Count + 1;
				numbers[match.Value] = number;
			}

			return $"<{label}-{number}>";
		});
	};

	/// <summary>Scrubs the values that the server generates on every run: GUIDs, stable references, short references, content hashes, and timestamps.</summary>
	public static Func<string, string> GeneratedValues { get; } = Chain(
		Numbered(@"\b[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\b", "guid"),
		Numbered(@"\b[A-Z]{2,5}_[0-9A-Z]{26}\b", "reference"),
		Numbered(@"\b[A-Z]{2,5}_[0-9A-Z]{6}\b", "short-reference"),
		Numbered(@"\b[0-9a-f]{64}\b", "hash"),
		Numbered(@"\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d+)?(Z|[+-]\d{2}:\d{2})", "timestamp"));

	/// <summary>Runs scrubbers in order.</summary>
	public static Func<string, string> Chain(params Func<string, string>[] scrubbers) => text => scrubbers.Aggregate(text, (current, scrub) => scrub(current));
}
