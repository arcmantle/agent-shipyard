using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AgentLogbook.Cli.Rendering;
using AgentLogbook.Client;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.ShipyardData;

namespace AgentLogbook.Cli.Hook;

/// <summary>
/// <c>alog hook agent-stop</c> is the command of an agent <c>Stop</c> hook (Claude Code, and the Copilot harness of VS Code, which use the same fields).
/// The host runs it when the agent ends a turn and sends the event as JSON on standard input. The command answers with one JSON object on standard output:
/// <c>{}</c> lets the agent finish, and <c>{"decision":"block","reason":"..."}</c> makes the agent take one more turn with the reason as its prompt.
/// On every stop event it scans the transcript for an unclosed orchestration run and sends an idempotent stop request with a 3-second HTTP timeout,
/// independently of <c>skillImprovement</c>. It also blocks once for each skill in a conversation when the skill improvement setting is on and the
/// transcript shows that the agent loaded a skill. A fault never blocks the agent: the command prints valid stop-hook JSON and writes the fault to standard error.
/// </summary>
internal static partial class HookCommand
{
	public const string Name = "hook";

	/// <summary>The word that the agent writes in its answer to the review prompt when the skill is not finished. The skill is then asked for again at a later stop.</summary>
	public const string NotFinished = "SKILL-NOT-FINISHED";

	internal static readonly TimeSpan OrchestrationStopTimeout = TimeSpan.FromSeconds(3);

	private const string Usage = "Usage: alog hook agent-stop (the hook event as JSON on standard input)";
	private const string StopHookReason = "Agent session stopped before closing orchestration run.";
	private const int KeepDays = 30;

	public static async Task<int> RunAsync(string[] args, TextWriter stdout, TextWriter stderr, TextReader stdin, string workingDirectory, Func<string, string?> getEnvironmentVariable, CancellationToken cancellationToken)
	{
		if (args is not ["agent-stop"])
		{
			HumanConsole.WriteLine(stderr, Usage);
			return 1;
		}

		var answer = new JsonObject();
		try
		{
			var input = await stdin.ReadToEndAsync(cancellationToken);
			using var document = JsonDocument.Parse(input);
			var root = document.RootElement;
			if (root.ValueKind == JsonValueKind.Object)
			{
				var transcript = Text(root, "transcript_path", "transcriptPath");
				if (transcript is not null && IsRegularFile(transcript))
				{
					var cwd = Text(root, "cwd", "workspaceRoot", "workspace_root");
					var workspace = cwd is not null && Directory.Exists(cwd) ? cwd : workingDirectory;
					await CleanupOrchestrationAsync(transcript, workspace, getEnvironmentVariable, stderr, cancellationToken);

					var folder = ShipyardLogbookFolder.Resolve(getEnvironmentVariable, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
					if (Decide(root, transcript, folder) is { } skill)
					{
						answer["decision"] = "block";
						answer["reason"] = Reason(skill);
					}
				}
			}
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			// The hook must never stop the agent because of a fault of its own, whatever the fault is.
			HumanConsole.WriteLine(stderr, $"alog hook: {exception.Message}");
			answer = [];
		}

		HumanConsole.WriteLine(stdout, answer.ToJsonString());
		return 0;
	}

	private static async Task CleanupOrchestrationAsync(
		string transcript,
		string workspace,
		Func<string, string?> getEnvironmentVariable,
		TextWriter stderr,
		CancellationToken cancellationToken)
	{
		try
		{
			var unclosed = OrchestrationTranscript.FindUnclosedRuns(transcript);
			if (unclosed.Count == 0)
			{
				return;
			}

			using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			timeoutCts.CancelAfter(OrchestrationStopTimeout);

			using var store = await WorkspaceStore.OpenAsync(workspace, getEnvironmentVariable, cancellationToken: timeoutCts.Token);
			foreach (var runId in unclosed)
			{
				try
				{
					await store.StopOrchestrationRunAsync(
						new StopOrchestrationRunRequest
						{
							RunId = runId,
							Status = "stopped",
							StopReason = StopHookReason,
							EndedBy = "stop-hook",
							Idempotent = true,
						},
						timeoutCts.Token);
				}
				catch (Exception exception) when (!timeoutCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
				{
					HumanConsole.WriteLine(stderr, $"alog hook: orchestration cleanup failed for {runId}: {exception.Message}");
				}
			}
		}
		catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
		{
			// Offline, slow, or failing API hosts must never block the agent or interfere with skillImprovement.
			HumanConsole.WriteLine(stderr, $"alog hook: orchestration cleanup failed: {exception.Message}");
		}
	}

	/// <summary>The skill to review, or null when the agent may finish.</summary>
	private static string? Decide(JsonElement root, string transcript, ShipyardLogbookFolder folder)
	{
		if (!new UserSettings(folder).SkillImprovement)
		{
			return null;
		}

		// The state belongs to the conversation, which is the transcript: a resumed or compacted session keeps its transcript.
		var state = State.Open(folder, transcript);
		var message = Text(root, "last_assistant_message", "lastAssistantMessage");
		if (Flag(root, "stop_hook_active", "stopHookActive"))
		{
			// The agent answered the review prompt. When it says that the skill is not finished, the skill is asked for again at a later stop.
			if (message is not null && message.Contains(NotFinished, StringComparison.Ordinal))
			{
				state.Reopen();
			}

			return null;
		}

		// An agent that asks the user a question has not finished its skill.
		if (message is not null && message.TrimEnd().EndsWith('?'))
		{
			return null;
		}

		state.Scan(transcript);
		return state.NextUnasked();
	}

	private static string Reason(string skill) =>
		$"Skill self-improvement: this conversation loaded the skill skill/{skill}. Run the Skill self-improvement steps of the operating contract for this skill now. " +
		$"If the skill is not finished yet, answer only the word {NotFinished}. If you did not start this skill yourself, or the run showed no real lesson, answer with one short sentence and stop.";

	private static bool IsRegularFile(string path)
	{
		var info = new FileInfo(path);
		return info.Exists && (info.Attributes & (FileAttributes.Directory | FileAttributes.Device)) == 0;
	}

	private static string? Text(JsonElement root, params string[] names)
	{
		foreach (var name in names)
		{
			if (root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text)
			{
				return text;
			}
		}

		return null;
	}

	private static bool Flag(JsonElement root, params string[] names) =>
		names.Any(name => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True);

	/// <summary>
	/// The state of one conversation in <c>hook-state/&lt;hash of the transcript path&gt;.txt</c>: the byte offset up to which the transcript was read
	/// (<c>offset N</c>), each skill that the agent loaded (<c>seen skill</c>), and each skill that the hook asked for (<c>asked skill</c>).
	/// Each stop reads only the new bytes of the transcript. Files older than <see cref="KeepDays"/> days are deleted.
	/// </summary>
	private sealed partial class State
	{
		private readonly string file;
		private long offset;
		private readonly List<string> seen = [];
		private readonly List<string> asked = [];

		private State(string file) => this.file = file;

		public static State Open(ShipyardLogbookFolder folder, string transcript)
		{
			var directory = Path.Combine(folder.Path, "hook-state");
			Directory.CreateDirectory(directory);
			var state = new State(Path.Combine(directory, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(transcript))))[..32].ToLowerInvariant() + ".txt"));
			if (File.Exists(state.file))
			{
				foreach (var line in File.ReadAllLines(state.file))
				{
					if (line.StartsWith("offset ", StringComparison.Ordinal) && long.TryParse(line.AsSpan(7), out var value))
					{
						state.offset = value;
					}
					else if (line.StartsWith("seen ", StringComparison.Ordinal))
					{
						state.seen.Add(line[5..]);
					}
					else if (line.StartsWith("asked ", StringComparison.Ordinal))
					{
						state.asked.Add(line[6..]);
					}
				}
			}

			Prune(directory);
			return state;
		}

		/// <summary>Reads the transcript from the saved offset and adds the skills that the agent loaded.</summary>
		public void Scan(string transcript)
		{
			using var stream = new FileStream(transcript, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
			if (stream.Length < offset)
			{
				// The transcript is shorter than before: it was replaced.
				offset = 0;
				seen.Clear();
				asked.Clear();
			}

			stream.Seek(offset, SeekOrigin.Begin);
			using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false);
			var read = offset;
			var buffer = new StringBuilder();
			int next;
			while ((next = reader.Read()) >= 0)
			{
				if (next != '\n')
				{
					buffer.Append((char)next);
					continue;
				}

				read += Encoding.UTF8.GetByteCount(buffer.ToString()) + 1;
				AddFrom(buffer.ToString());
				buffer.Clear();
			}

			// A last line without a line break may be unfinished: read it again at the next stop.
			offset = read;
			File.WriteAllLines(file, Lines());
		}

		/// <summary>The first skill that the agent loaded and that the hook did not ask for yet. The hook marks it as asked.</summary>
		public string? NextUnasked()
		{
			var skill = seen.FirstOrDefault(candidate => !asked.Contains(candidate));
			if (skill is not null)
			{
				asked.Add(skill);
				File.WriteAllLines(file, Lines());
			}

			return skill;
		}

		/// <summary>The skill that the hook asked for last is asked for again at a later stop.</summary>
		public void Reopen()
		{
			if (asked.Count > 0)
			{
				asked.RemoveAt(asked.Count - 1);
				File.WriteAllLines(file, Lines());
			}
		}

		private IEnumerable<string> Lines() => [$"offset {offset}", .. seen.Select(skill => $"seen {skill}"), .. asked.Select(skill => $"asked {skill}")];

		private void AddFrom(string line)
		{
			if (line.Length == 0 || line[0] != '{')
			{
				return;
			}

			try
			{
				using var entry = JsonDocument.Parse(line);
				foreach (var skill in Skills(entry.RootElement))
				{
					if (!seen.Contains(skill))
					{
						seen.Add(skill);
					}
				}
			}
			catch (JsonException)
			{
				// A line that is not JSON holds no tool call.
			}
		}

		/// <summary>The skills of the tool calls in one transcript entry. Only a <c>tool_use</c> object counts: text of a tool result, of the user, or of a document is a string and never matches.</summary>
		private static IEnumerable<string> Skills(JsonElement element)
		{
			switch (element.ValueKind)
			{
				case JsonValueKind.Array:
					foreach (var item in element.EnumerateArray())
					{
						foreach (var skill in Skills(item))
						{
							yield return skill;
						}
					}

					break;
				case JsonValueKind.Object:
					if (element.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String && type.GetString() == "tool_use" && element.TryGetProperty("input", out var input))
					{
						var name = element.TryGetProperty("name", out var toolName) && toolName.ValueKind == JsonValueKind.String ? toolName.GetString() ?? "" : "";
						if (name.EndsWith("instruction_retrieve", StringComparison.Ordinal) && input.ValueKind == JsonValueKind.Object)
						{
							foreach (var key in ShellCommands.KeysOf(input))
							{
								if (SkillName(key) is { } fromKey)
								{
									yield return fromKey;
								}
							}
						}
						else if ((name.EndsWith("run_code_read", StringComparison.Ordinal) || name.EndsWith("run_code_write", StringComparison.Ordinal))
							&& input.ValueKind == JsonValueKind.Object
							&& input.TryGetProperty("code", out var code)
							&& code.ValueKind == JsonValueKind.String)
						{
							foreach (Match match in CodeModeSkillRetrievePattern().Matches(code.GetString() ?? ""))
							{
								if (SkillName(match.Groups[1].Value) is { } fromCode)
								{
									yield return fromCode;
								}
							}
						}
						else if (input.ValueKind == JsonValueKind.Object && input.TryGetProperty("command", out var command) && command.ValueKind == JsonValueKind.String)
						{
							foreach (var skill in ShellCommands.SkillRetrievals(command.GetString() ?? ""))
							{
								yield return skill;
							}
						}

						yield break;
					}

					foreach (var property in element.EnumerateObject())
					{
						foreach (var skill in Skills(property.Value))
						{
							yield return skill;
						}
					}

					break;
			}
		}

		private static string? SkillName(string? key) =>
			key is not null && key.StartsWith("skill/", StringComparison.Ordinal) && SkillNamePattern().IsMatch(key.AsSpan(6)) ? key[6..] : null;

		[GeneratedRegex("^[a-z0-9][a-z0-9-]*$", RegexOptions.CultureInvariant)]
		private static partial Regex SkillNamePattern();

		[GeneratedRegex("""logbook\.instructions\.retrieve\s*\([^)]*?["'](skill/[a-z0-9][a-z0-9-]*)["']""", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
		private static partial Regex CodeModeSkillRetrievePattern();

		private static void Prune(string directory)
		{
			foreach (var old in Directory.EnumerateFiles(directory, "*.txt").Where(path => File.GetLastWriteTimeUtc(path) < DateTime.UtcNow.AddDays(-KeepDays)))
			{
				File.Delete(old);
			}
		}
	}
}
