using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentLogbook.Mcp.CodeMode;

/// <summary>Executes Code Mode JavaScript scripts in an external <c>bun</c> or <c>node</c> child process inside a soft <c>node:vm</c> sandbox.</summary>
public static class CodeModeSandboxRunner
{
	private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
	private static readonly ConcurrentDictionary<string, string> ResolvedExecutables = new(StringComparer.Ordinal);

	/// <summary>Executes <paramref name="code"/> in a soft <c>node:vm</c> sandbox with enforced timeout, call, and payload limits.</summary>
	public static async Task<CodeModeExecutionResult> ExecuteAsync(
		string code,
		CodeModeHostCallHandler hostCallHandler,
		CodeModeExecutionOptions? options = null,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(code);
		ArgumentNullException.ThrowIfNull(hostCallHandler);

		options ??= new CodeModeExecutionOptions();
		var timeout = ValidateAndResolveTimeout(options.Timeout);
		if (options.MaxCalls <= 0)
		{
			throw new ArgumentOutOfRangeException(nameof(options), options.MaxCalls, "MaxCalls must be greater than zero.");
		}

		if (options.MaxPayloadBytes <= 0)
		{
			throw new ArgumentOutOfRangeException(nameof(options), options.MaxPayloadBytes, "MaxPayloadBytes must be greater than zero.");
		}

		CodeModeRuntime runtime;
		if (options.RuntimeOverride is not null)
		{
			runtime = options.RuntimeOverride;
		}
		else if (!CodeModeRuntimeResolver.TryResolve(options.GetEnvironmentVariable, out runtime))
		{
			return new CodeModeExecutionResult(
				Ok: false,
				Value: null,
				Error: new CodeModeError("runtime_not_found", CodeModeRuntimeNotFoundException.DefaultMessage),
				Calls: [],
				Console: [],
				Runtime: null);
		}

		var executablePath = await ResolveDirectExecutableAsync(runtime, cancellationToken);
		var executePayload = BuildExecuteMessage(code, timeout, options);
		var executeBytes = SerializeLine(executePayload);
		if (executeBytes.Length > options.MaxPayloadBytes)
		{
			return new CodeModeExecutionResult(
				Ok: false,
				Value: null,
				Error: new CodeModeError("payload_limit_exceeded", $"IPC payload exceeded the {options.MaxPayloadBytes} byte limit."),
				Calls: [],
				Console: [],
				Runtime: runtime.Kind);
		}

		var calls = new ConcurrentQueue<CodeModeCallRecord>();
		var callCount = 0;

		using var timeoutCts = new CancellationTokenSource(timeout);
		using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
		using var abortCts = CancellationTokenSource.CreateLinkedTokenSource(linkedCts.Token);

		CodeModeError? fatalError = null;
		void TriggerFatalError(CodeModeError error)
		{
			if (Interlocked.CompareExchange(ref fatalError, error, null) is null)
			{
				try
				{
					abortCts.Cancel();
				}
				catch (ObjectDisposedException)
				{
				}
			}
		}

		var (process, tempHarnessPath) = StartChildProcess(executablePath);
		using var childProcess = process;
		var stderrTask = childProcess.StandardError.ReadToEndAsync(CancellationToken.None);
		using var stdinLock = new SemaphoreSlim(1, 1);
		var activeCalls = new ConcurrentBag<Task>();

		try
		{
			await WriteLineAsync(childProcess.StandardInput.BaseStream, stdinLock, executeBytes, abortCts.Token);

			CodeModeExecutionResult? completedResult = null;
			var lineReader = new BoundedLineReader(childProcess.StandardOutput.BaseStream, options.MaxPayloadBytes);

			while (!abortCts.IsCancellationRequested)
			{
				var lineResult = await lineReader.ReadLineAsync(abortCts.Token);
				if (lineResult.PayloadExceeded)
				{
					TriggerFatalError(new CodeModeError(
						"payload_limit_exceeded",
						$"IPC payload from script exceeded the {options.MaxPayloadBytes} byte limit."));
					break;
				}

				if (lineResult.Line is null)
				{
					break;
				}

				if (lineResult.Line.Length == 0)
				{
					continue;
				}

				JsonObject? message;
				try
				{
					message = JsonNode.Parse(lineResult.Line) as JsonObject;
				}
				catch (JsonException)
				{
					continue;
				}

				if (message is null)
				{
					continue;
				}

				var method = message["method"]?.GetValue<string>();
				if (method == "call")
				{
					var callId = message["id"]?.DeepClone();
					var parameters = message["params"] as JsonObject;
					var operation = parameters?["operation"]?.GetValue<string>() ?? string.Empty;
					var arguments = parameters?["arguments"]?.DeepClone();

					var currentCall = Interlocked.Increment(ref callCount);
					if (currentCall > options.MaxCalls)
					{
						calls.Enqueue(new CodeModeCallRecord(operation, Ok: false, DurationMs: 0, Error: $"Exceeded maximum of {options.MaxCalls} API calls per script."));
						TriggerFatalError(new CodeModeError(
							"call_limit_exceeded",
							$"Script exceeded the maximum limit of {options.MaxCalls} API calls."));
						break;
					}

					var callTask = HandleHostCallAsync(
						callId,
						operation,
						arguments,
						hostCallHandler,
						calls,
						childProcess.StandardInput.BaseStream,
						stdinLock,
						options.MaxPayloadBytes,
						TriggerFatalError,
						abortCts.Token);
					activeCalls.Add(callTask);
				}
				else if (method == "complete")
				{
					completedResult = ParseCompletion(message["params"] as JsonObject, calls.ToArray(), runtime.Kind);
					break;
				}
			}

			if (completedResult is not null && fatalError is null)
			{
				CancelQuietly(abortCts);
				await WaitForExitQuietlyAsync(childProcess, TimeSpan.FromSeconds(2));
				await WaitForActiveCallsQuietlyAsync(activeCalls);
				return completedResult;
			}

			CancelQuietly(abortCts);
			KillProcessTreeQuietly(childProcess);
			await WaitForExitQuietlyAsync(childProcess, TimeSpan.FromSeconds(2));
			await WaitForActiveCallsQuietlyAsync(activeCalls);

			if (fatalError is not null)
			{
				return new CodeModeExecutionResult(
					Ok: false,
					Value: null,
					Error: fatalError,
					Calls: calls.ToArray(),
					Console: [],
					Runtime: runtime.Kind);
			}

			if (timeoutCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
			{
				return new CodeModeExecutionResult(
					Ok: false,
					Value: null,
					Error: new CodeModeError("timeout", $"Script execution exceeded the {(long)timeout.TotalMilliseconds} ms timeout."),
					Calls: calls.ToArray(),
					Console: [],
					Runtime: runtime.Kind);
			}

			cancellationToken.ThrowIfCancellationRequested();

			var stderr = await ReadStderrQuietlyAsync(stderrTask);
			var crashMessage = string.IsNullOrWhiteSpace(stderr)
				? $"JavaScript runtime exited unexpectedly with code {childProcess.ExitCode}."
				: $"JavaScript runtime exited unexpectedly with code {childProcess.ExitCode}: {stderr.Trim()}";

			return new CodeModeExecutionResult(
				Ok: false,
				Value: null,
				Error: new CodeModeError("runtime_error", crashMessage),
				Calls: calls.ToArray(),
				Console: [],
				Runtime: runtime.Kind);
		}
		catch (OperationCanceledException) when (fatalError is not null)
		{
			CancelQuietly(abortCts);
			KillProcessTreeQuietly(childProcess);
			await WaitForExitQuietlyAsync(childProcess, TimeSpan.FromSeconds(2));
			await WaitForActiveCallsQuietlyAsync(activeCalls);

			return new CodeModeExecutionResult(
				Ok: false,
				Value: null,
				Error: fatalError,
				Calls: calls.ToArray(),
				Console: [],
				Runtime: runtime.Kind);
		}
		catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
		{
			CancelQuietly(abortCts);
			KillProcessTreeQuietly(childProcess);
			await WaitForExitQuietlyAsync(childProcess, TimeSpan.FromSeconds(2));
			await WaitForActiveCallsQuietlyAsync(activeCalls);

			return new CodeModeExecutionResult(
				Ok: false,
				Value: null,
				Error: new CodeModeError("timeout", $"Script execution exceeded the {(long)timeout.TotalMilliseconds} ms timeout."),
				Calls: calls.ToArray(),
				Console: [],
				Runtime: runtime.Kind);
		}
		finally
		{
			CancelQuietly(abortCts);
			KillProcessTreeQuietly(childProcess);
			await WaitForExitQuietlyAsync(childProcess, TimeSpan.FromSeconds(2));
			await WaitForActiveCallsQuietlyAsync(activeCalls);
			TryDeleteFileQuietly(tempHarnessPath);
		}
	}

	internal static TimeSpan ValidateAndResolveTimeout(TimeSpan? requested)
	{
		var effective = requested ?? CodeModeLimits.DefaultTimeout;
		if (effective <= TimeSpan.Zero)
		{
			throw new ArgumentOutOfRangeException(nameof(requested), effective, "Timeout must be greater than zero.");
		}

		if (effective > CodeModeLimits.MaxTimeout)
		{
			throw new ArgumentOutOfRangeException(
				nameof(requested),
				effective,
				$"Timeout cannot exceed {(int)CodeModeLimits.MaxTimeout.TotalSeconds} seconds.");
		}

		return effective;
	}

	private static (Process Process, string? TempHarnessPath) StartChildProcess(string executablePath)
	{
		var isWindows = OperatingSystem.IsWindows();
		string? tempHarnessPath = null;
		if (isWindows && CodeModeRuntimeResolver.IsWindowsBatchFile(executablePath))
		{
			tempHarnessPath = Path.Combine(
				Path.GetTempPath(),
				$"agent-logbook-code-mode-{Guid.NewGuid():N}.cjs");
			File.WriteAllText(tempHarnessPath, CodeModeHarness.Script, Utf8NoBom);
		}

		var startInfo = CreateChildStartInfo(
			executablePath,
			tempHarnessPath,
			isWindows,
			Environment.GetEnvironmentVariable);

		var process = new Process { StartInfo = startInfo };
		try
		{
			if (!process.Start())
			{
				throw new InvalidOperationException($"Failed to start JavaScript runtime process '{executablePath}'.");
			}

			return (process, tempHarnessPath);
		}
		catch
		{
			process.Dispose();
			TryDeleteFileQuietly(tempHarnessPath);
			throw;
		}
	}

	internal static ProcessStartInfo CreateChildStartInfo(
		string executablePath,
		string? harnessFilePath,
		bool isWindows,
		Func<string, string?>? getEnvironmentVariable = null)
	{
		getEnvironmentVariable ??= Environment.GetEnvironmentVariable;
		var isWindowsBatch = isWindows && CodeModeRuntimeResolver.IsWindowsBatchFile(executablePath);

		ProcessStartInfo startInfo;
		if (isWindowsBatch)
		{
			if (string.IsNullOrWhiteSpace(harnessFilePath))
			{
				throw new ArgumentException("A temporary harness file path is required for Windows batch runtimes.", nameof(harnessFilePath));
			}

			startInfo = new ProcessStartInfo
			{
				FileName = ResolveWindowsCommandShell(getEnvironmentVariable),
				Arguments = BuildWindowsBatchArguments(executablePath, [harnessFilePath]),
				UseShellExecute = false,
				RedirectStandardInput = true,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				CreateNoWindow = true,
				StandardInputEncoding = Utf8NoBom,
				StandardOutputEncoding = Utf8NoBom,
				StandardErrorEncoding = Utf8NoBom,
			};
		}
		else
		{
			startInfo = new ProcessStartInfo
			{
				FileName = executablePath,
				UseShellExecute = false,
				RedirectStandardInput = true,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				CreateNoWindow = true,
				StandardInputEncoding = Utf8NoBom,
				StandardOutputEncoding = Utf8NoBom,
				StandardErrorEncoding = Utf8NoBom,
			};
			startInfo.ArgumentList.Add("-e");
			startInfo.ArgumentList.Add(CodeModeHarness.Script);
		}

		startInfo.Environment.Clear();
		if (isWindows)
		{
			CopyEnvironmentVariableIfPresent(startInfo.Environment, "SystemRoot", getEnvironmentVariable, "SystemRoot", "SYSTEMROOT");
			if (isWindowsBatch)
			{
				CopyEnvironmentVariableIfPresent(startInfo.Environment, "ComSpec", getEnvironmentVariable, "ComSpec", "COMSPEC");
				CopyEnvironmentVariableIfPresent(startInfo.Environment, "PATH", getEnvironmentVariable, "PATH", "Path");
				CopyEnvironmentVariableIfPresent(startInfo.Environment, "PATHEXT", getEnvironmentVariable, "PATHEXT", "PathExt");
				CopyEnvironmentVariableIfPresent(startInfo.Environment, "WINDIR", getEnvironmentVariable, "WINDIR", "windir");
			}
		}

		return startInfo;
	}

	internal static ProcessStartInfo CreateProbeStartInfo(
		string executablePath,
		bool isWindows,
		Func<string, string?>? getEnvironmentVariable = null)
	{
		getEnvironmentVariable ??= Environment.GetEnvironmentVariable;
		const string probeExpression = "process.stdout.write(process.execPath)";

		if (isWindows && CodeModeRuntimeResolver.IsWindowsBatchFile(executablePath))
		{
			return new ProcessStartInfo
			{
				FileName = ResolveWindowsCommandShell(getEnvironmentVariable),
				Arguments = BuildWindowsBatchArguments(executablePath, ["-e", probeExpression]),
				UseShellExecute = false,
				RedirectStandardInput = true,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				CreateNoWindow = true,
				StandardOutputEncoding = Utf8NoBom,
				StandardErrorEncoding = Utf8NoBom,
			};
		}

		var probeInfo = new ProcessStartInfo
		{
			FileName = executablePath,
			UseShellExecute = false,
			RedirectStandardInput = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			CreateNoWindow = true,
			StandardOutputEncoding = Utf8NoBom,
			StandardErrorEncoding = Utf8NoBom,
		};
		probeInfo.ArgumentList.Add("-e");
		probeInfo.ArgumentList.Add(probeExpression);
		return probeInfo;
	}

	internal static bool TryParseResolvedExecutablePath(
		string? output,
		bool isWindows,
		Func<string, bool> fileExists,
		out string resolvedPath)
	{
		if (string.IsNullOrWhiteSpace(output))
		{
			resolvedPath = string.Empty;
			return false;
		}

		var trimmed = output.Trim().Trim('\uFEFF');
		if (IsValidDirectExecutable(trimmed, isWindows, fileExists))
		{
			resolvedPath = trimmed;
			return true;
		}

		var lines = trimmed.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
		for (var i = lines.Length - 1; i >= 0; i--)
		{
			var candidate = lines[i].Trim('\uFEFF').Trim('"');
			if (IsValidDirectExecutable(candidate, isWindows, fileExists))
			{
				resolvedPath = candidate;
				return true;
			}
		}

		resolvedPath = string.Empty;
		return false;
	}

	private static bool IsValidDirectExecutable(string candidate, bool isWindows, Func<string, bool> fileExists) =>
		candidate.Length > 0
		&& (!isWindows || !CodeModeRuntimeResolver.IsWindowsBatchFile(candidate))
		&& fileExists(candidate);

	private static async Task<string> ResolveDirectExecutableAsync(CodeModeRuntime runtime, CancellationToken cancellationToken)
	{
		if (ResolvedExecutables.TryGetValue(runtime.ExecutablePath, out var cached))
		{
			return cached;
		}

		var fileName = Path.GetFileNameWithoutExtension(runtime.ExecutablePath);
		if (!fileName.Equals("bun", StringComparison.OrdinalIgnoreCase)
			&& !fileName.Equals("node", StringComparison.OrdinalIgnoreCase))
		{
			return runtime.ExecutablePath;
		}

		var isWindows = OperatingSystem.IsWindows();
		Process? probe = null;
		try
		{
			using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			probeCts.CancelAfter(TimeSpan.FromSeconds(3));

			var probeInfo = CreateProbeStartInfo(runtime.ExecutablePath, isWindows, Environment.GetEnvironmentVariable);
			probe = Process.Start(probeInfo);
			if (probe is not null)
			{
				probe.StandardInput.Close();
				var stdoutTask = probe.StandardOutput.ReadToEndAsync(probeCts.Token);
				var stderrTask = probe.StandardError.ReadToEndAsync(CancellationToken.None);
				var output = await stdoutTask;
				await probe.WaitForExitAsync(probeCts.Token);
				_ = await ReadStderrQuietlyAsync(stderrTask);

				if (probe.ExitCode == 0 && TryParseResolvedExecutablePath(output, isWindows, File.Exists, out var resolvedPath))
				{
					ResolvedExecutables[runtime.ExecutablePath] = resolvedPath;
					return resolvedPath;
				}
			}
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			if (probe is not null)
			{
				KillProcessTreeQuietly(probe);
			}

			throw;
		}
		catch
		{
			if (probe is not null)
			{
				KillProcessTreeQuietly(probe);
			}
			// Fall back to the resolved path on PATH if the shim probe does not apply.
		}
		finally
		{
			probe?.Dispose();
		}

		ResolvedExecutables[runtime.ExecutablePath] = runtime.ExecutablePath;
		return runtime.ExecutablePath;
	}

	private static string ResolveWindowsCommandShell(Func<string, string?> getEnvironmentVariable)
	{
		var comSpec = getEnvironmentVariable("ComSpec") ?? getEnvironmentVariable("COMSPEC");
		return string.IsNullOrWhiteSpace(comSpec) ? "cmd.exe" : comSpec;
	}

	private static void CopyEnvironmentVariableIfPresent(
		IDictionary<string, string?> target,
		string targetKey,
		Func<string, string?> getEnvironmentVariable,
		params string[] sourceKeys)
	{
		foreach (var key in sourceKeys)
		{
			var value = getEnvironmentVariable(key);
			if (!string.IsNullOrEmpty(value))
			{
				target[targetKey] = value;
				return;
			}
		}
	}

	internal static string BuildWindowsBatchArguments(string command, IReadOnlyList<string> arguments)
	{
		var builder = new StringBuilder("/d /s /c \"");
		builder.Append(QuoteWindowsCmdArgument(command, alwaysQuote: true));
		foreach (var argument in arguments)
		{
			builder.Append(' ');
			builder.Append(QuoteWindowsCmdArgument(argument));
		}

		builder.Append('"');
		return builder.ToString();
	}

	private static string QuoteWindowsCmdArgument(string argument, bool alwaysQuote = false)
	{
		if (argument.Length == 0)
		{
			return "\"\"";
		}

		if (!alwaysQuote && !NeedsWindowsCmdQuoting(argument))
		{
			return argument;
		}

		var builder = new StringBuilder(argument.Length + 2);
		var inQuotes = false;
		var backslashes = 0;

		void OpenQuotes()
		{
			if (!inQuotes)
			{
				builder.Append('"');
				inQuotes = true;
			}
		}

		void CloseQuotes()
		{
			if (inQuotes)
			{
				builder.Append('"');
				inQuotes = false;
			}
		}

		foreach (var character in argument)
		{
			if (character == '\\')
			{
				backslashes++;
				continue;
			}

			if (character == '"')
			{
				if (backslashes > 0)
				{
					OpenQuotes();
					builder.Append('\\', backslashes * 2);
					backslashes = 0;
				}

				CloseQuotes();
				builder.Append(@"\^""");
				continue;
			}

			if (character is '%' or '!')
			{
				if (backslashes > 0)
				{
					OpenQuotes();
					builder.Append('\\', backslashes * 2);
					backslashes = 0;
				}

				CloseQuotes();
				builder.Append('^').Append(character);
				continue;
			}

			OpenQuotes();
			if (backslashes > 0)
			{
				builder.Append('\\', backslashes);
				backslashes = 0;
			}

			builder.Append(character);
		}

		if (backslashes > 0)
		{
			OpenQuotes();
			builder.Append('\\', backslashes * 2);
		}

		CloseQuotes();
		return builder.ToString();
	}

	private static bool NeedsWindowsCmdQuoting(string argument)
	{
		foreach (var character in argument)
		{
			if (char.IsWhiteSpace(character) || character is '"' or '&' or '|' or '<' or '>' or '(' or ')' or '^' or '%' or '!' or ',' or ';' or '=')
			{
				return true;
			}
		}

		return false;
	}

	private static void TryDeleteFileQuietly(string? path)
	{
		if (string.IsNullOrEmpty(path))
		{
			return;
		}

		try
		{
			if (File.Exists(path))
			{
				File.Delete(path);
			}
		}
		catch
		{
		}
	}

	private static JsonObject BuildExecuteMessage(string code, TimeSpan timeout, CodeModeExecutionOptions options)
	{
		JsonArray? operationsArray = null;
		if (options.Operations is not null)
		{
			operationsArray = new JsonArray();
			foreach (var op in options.Operations)
			{
				operationsArray.Add((JsonNode?)JsonValue.Create(op));
			}
		}

		return new JsonObject
		{
			["jsonrpc"] = "2.0",
			["method"] = "execute",
			["params"] = new JsonObject
			{
				["code"] = code,
				["timeoutMs"] = (long)timeout.TotalMilliseconds,
				["maxCalls"] = options.MaxCalls,
				["maxPayloadBytes"] = options.MaxPayloadBytes,
				["operations"] = operationsArray,
			},
		};
	}

	private static async Task HandleHostCallAsync(
		JsonNode? callId,
		string operation,
		JsonNode? arguments,
		CodeModeHostCallHandler handler,
		ConcurrentQueue<CodeModeCallRecord> calls,
		Stream stdin,
		SemaphoreSlim stdinLock,
		int maxPayloadBytes,
		Action<CodeModeError> triggerFatalError,
		CancellationToken cancellationToken)
	{
		var sw = Stopwatch.StartNew();
		JsonObject response;
		try
		{
			var result = await handler(operation, arguments, cancellationToken);
			sw.Stop();
			calls.Enqueue(new CodeModeCallRecord(operation, Ok: true, DurationMs: sw.ElapsedMilliseconds));
			response = new JsonObject
			{
				["jsonrpc"] = "2.0",
				["id"] = callId,
				["result"] = result?.DeepClone(),
			};
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			sw.Stop();
			calls.Enqueue(new CodeModeCallRecord(operation, Ok: false, DurationMs: sw.ElapsedMilliseconds, Error: "Cancelled."));
			return;
		}
		catch (Exception ex)
		{
			sw.Stop();
			calls.Enqueue(new CodeModeCallRecord(operation, Ok: false, DurationMs: sw.ElapsedMilliseconds, Error: ex.Message));
			response = new JsonObject
			{
				["jsonrpc"] = "2.0",
				["id"] = callId,
				["error"] = new JsonObject
				{
					["code"] = "host_call_error",
					["message"] = ex.Message,
				},
			};
		}

		var bytes = SerializeLine(response);
		if (bytes.Length > maxPayloadBytes)
		{
			triggerFatalError(new CodeModeError(
				"payload_limit_exceeded",
				$"IPC response payload for '{operation}' exceeded the {maxPayloadBytes} byte limit."));
			return;
		}

		try
		{
			await WriteLineAsync(stdin, stdinLock, bytes, cancellationToken);
		}
		catch (OperationCanceledException)
		{
		}
		catch (IOException)
		{
		}
	}

	private static CodeModeExecutionResult ParseCompletion(
		JsonObject? parameters,
		CodeModeCallRecord[] calls,
		CodeModeRuntimeKind runtimeKind)
	{
		var ok = parameters?["ok"]?.GetValue<bool>() ?? false;
		var value = parameters?["value"]?.DeepClone();

		CodeModeError? error = null;
		if (parameters?["error"] is JsonObject errObj)
		{
			error = new CodeModeError(
				Code: errObj["code"]?.GetValue<string>() ?? "script_error",
				Message: errObj["message"]?.GetValue<string>() ?? "Script failed.",
				Stack: errObj["stack"]?.GetValue<string>());
		}

		var consoleEntries = new List<CodeModeConsoleEntry>();
		if (parameters?["console"] is JsonArray consoleArray)
		{
			foreach (var item in consoleArray)
			{
				if (item is JsonObject entry)
				{
					consoleEntries.Add(new CodeModeConsoleEntry(
						Level: entry["level"]?.GetValue<string>() ?? "log",
						Message: entry["message"]?.GetValue<string>() ?? string.Empty));
				}
			}
		}

		return new CodeModeExecutionResult(
			Ok: ok,
			Value: value,
			Error: error,
			Calls: calls,
			Console: consoleEntries,
			Runtime: runtimeKind);
	}

	private static byte[] SerializeLine(JsonObject message)
	{
		var json = message.ToJsonString(McpJson.Result);
		var byteCount = Utf8NoBom.GetByteCount(json);
		var buffer = new byte[byteCount + 1];
		Utf8NoBom.GetBytes(json, buffer);
		buffer[byteCount] = (byte)'\n';
		return buffer;
	}

	private static async Task WriteLineAsync(Stream stdin, SemaphoreSlim stdinLock, byte[] bytes, CancellationToken cancellationToken)
	{
		await stdinLock.WaitAsync(cancellationToken);
		try
		{
			await stdin.WriteAsync(bytes, cancellationToken);
			await stdin.FlushAsync(cancellationToken);
		}
		finally
		{
			stdinLock.Release();
		}
	}

	private readonly record struct BoundedLineResult(string? Line, bool PayloadExceeded);

	private sealed class BoundedLineReader(Stream stream, int maxPayloadBytes)
	{
		private readonly byte[] _buffer = new byte[8192];
		private int _offset;
		private int _count;

		public async Task<BoundedLineResult> ReadLineAsync(CancellationToken cancellationToken)
		{
			using var lineBuffer = new MemoryStream();

			while (true)
			{
				if (_offset == _count)
				{
					_offset = 0;
					_count = await stream.ReadAsync(_buffer.AsMemory(), cancellationToken);
					if (_count == 0)
					{
						if (lineBuffer.Length == 0)
						{
							return new BoundedLineResult(null, PayloadExceeded: false);
						}

						break;
					}
				}

				var span = _buffer.AsSpan(_offset, _count - _offset);
				var newlineIndex = span.IndexOf((byte)'\n');
				var chunkLength = newlineIndex >= 0 ? newlineIndex : span.Length;

				if (lineBuffer.Length + chunkLength > maxPayloadBytes)
				{
					return new BoundedLineResult(null, PayloadExceeded: true);
				}

				if (chunkLength > 0)
				{
					lineBuffer.Write(span[..chunkLength]);
				}

				if (newlineIndex >= 0)
				{
					_offset += newlineIndex + 1;
					break;
				}

				_offset = _count;
			}

			var raw = lineBuffer.GetBuffer();
			var length = (int)lineBuffer.Length;
			if (length > 0 && raw[length - 1] == (byte)'\r')
			{
				length--;
			}

			return new BoundedLineResult(Utf8NoBom.GetString(raw, 0, length), PayloadExceeded: false);
		}
	}

	private static void CancelQuietly(CancellationTokenSource cts)
	{
		try
		{
			cts.Cancel();
		}
		catch (ObjectDisposedException)
		{
		}
	}

	private static void KillProcessTreeQuietly(Process process)
	{
		try
		{
			if (!process.HasExited)
			{
				process.Kill(entireProcessTree: true);
			}
		}
		catch
		{
		}
	}

	private static async Task WaitForExitQuietlyAsync(Process process, TimeSpan waitTimeout)
	{
		try
		{
			if (process.HasExited)
			{
				return;
			}

			using var cts = new CancellationTokenSource(waitTimeout);
			await process.WaitForExitAsync(cts.Token);
		}
		catch
		{
		}
	}

	private static async Task WaitForActiveCallsQuietlyAsync(ConcurrentBag<Task> activeCalls)
	{
		try
		{
			await Task.WhenAll(activeCalls);
		}
		catch
		{
		}
	}

	private static async Task<string> ReadStderrQuietlyAsync(Task<string> stderrTask)
	{
		try
		{
			using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
			return await stderrTask.WaitAsync(cts.Token);
		}
		catch
		{
			return string.Empty;
		}
	}
}
