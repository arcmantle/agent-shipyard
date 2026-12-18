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

		using var process = StartChildProcess(executablePath);
		var stderrTask = process.StandardError.ReadToEndAsync(CancellationToken.None);
		using var stdinLock = new SemaphoreSlim(1, 1);
		var activeCalls = new ConcurrentBag<Task>();

		try
		{
			await WriteLineAsync(process.StandardInput.BaseStream, stdinLock, executeBytes, abortCts.Token);

			CodeModeExecutionResult? completedResult = null;
			var lineReader = new BoundedLineReader(process.StandardOutput.BaseStream, options.MaxPayloadBytes);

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
						process.StandardInput.BaseStream,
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
				await WaitForExitQuietlyAsync(process, TimeSpan.FromSeconds(2));
				await WaitForActiveCallsQuietlyAsync(activeCalls);
				return completedResult;
			}

			CancelQuietly(abortCts);
			KillProcessTreeQuietly(process);
			await WaitForExitQuietlyAsync(process, TimeSpan.FromSeconds(2));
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
				? $"JavaScript runtime exited unexpectedly with code {process.ExitCode}."
				: $"JavaScript runtime exited unexpectedly with code {process.ExitCode}: {stderr.Trim()}";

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
			KillProcessTreeQuietly(process);
			await WaitForExitQuietlyAsync(process, TimeSpan.FromSeconds(2));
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
			KillProcessTreeQuietly(process);
			await WaitForExitQuietlyAsync(process, TimeSpan.FromSeconds(2));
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
			KillProcessTreeQuietly(process);
			await WaitForExitQuietlyAsync(process, TimeSpan.FromSeconds(2));
			await WaitForActiveCallsQuietlyAsync(activeCalls);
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

	private static Process StartChildProcess(string executablePath)
	{
		var startInfo = new ProcessStartInfo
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

		var windowsSystemRoot = OperatingSystem.IsWindows() ? Environment.GetEnvironmentVariable("SystemRoot") : null;
		startInfo.Environment.Clear();
		if (!string.IsNullOrEmpty(windowsSystemRoot))
		{
			startInfo.Environment["SystemRoot"] = windowsSystemRoot;
		}

		var process = new Process { StartInfo = startInfo };
		if (!process.Start())
		{
			throw new InvalidOperationException($"Failed to start JavaScript runtime process '{executablePath}'.");
		}

		return process;
	}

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

		try
		{
			using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			probeCts.CancelAfter(TimeSpan.FromSeconds(3));

			var probeInfo = new ProcessStartInfo
			{
				FileName = runtime.ExecutablePath,
				UseShellExecute = false,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				CreateNoWindow = true,
			};
			probeInfo.ArgumentList.Add("-e");
			probeInfo.ArgumentList.Add("process.stdout.write(process.execPath)");

			using var probe = Process.Start(probeInfo);
			if (probe is not null)
			{
				var output = (await probe.StandardOutput.ReadToEndAsync(probeCts.Token)).Trim();
				await probe.WaitForExitAsync(probeCts.Token);
				if (probe.ExitCode == 0 && output.Length > 0 && File.Exists(output))
				{
					ResolvedExecutables[runtime.ExecutablePath] = output;
					return output;
				}
			}
		}
		catch
		{
			// Fall back to the resolved path on PATH if the shim probe does not apply.
		}

		ResolvedExecutables[runtime.ExecutablePath] = runtime.ExecutablePath;
		return runtime.ExecutablePath;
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
