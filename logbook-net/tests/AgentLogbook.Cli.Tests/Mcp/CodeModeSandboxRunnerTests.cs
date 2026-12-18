using AgentLogbook.Mcp.CodeMode;

namespace AgentLogbook.Cli.Tests.Mcp;

public class CodeModeSandboxRunnerTests
{
	[Test]
	public async Task Runtime_resolver_prefers_bun_over_node_even_when_node_is_earlier_on_path()
	{
		var root = Directory.CreateTempSubdirectory("logbook-runtime-");
		try
		{
			var nodeDir = Directory.CreateDirectory(Path.Combine(root.FullName, "node-bin")).FullName;
			var bunDir = Directory.CreateDirectory(Path.Combine(root.FullName, "bun-bin")).FullName;
			var nodeName = OperatingSystem.IsWindows() ? "node.exe" : "node";
			var bunName = OperatingSystem.IsWindows() ? "bun.exe" : "bun";
			var nodePath = Path.Combine(nodeDir, nodeName);
			var bunPath = Path.Combine(bunDir, bunName);
			await File.WriteAllTextAsync(nodePath, string.Empty);
			await File.WriteAllTextAsync(bunPath, string.Empty);

			var pathValue = $"{nodeDir}{Path.PathSeparator}{bunDir}";
			var runtime = CodeModeRuntimeResolver.Resolve(name => name.Equals("PATH", StringComparison.OrdinalIgnoreCase) ? pathValue : null);

			await Assert.That(runtime.Kind).IsEqualTo(CodeModeRuntimeKind.Bun);
			await Assert.That(runtime.ExecutablePath).IsEqualTo(bunPath);
		}
		finally
		{
			root.Delete(recursive: true);
		}
	}

	[Test]
	public async Task Runtime_resolver_falls_back_to_node_when_bun_is_unavailable()
	{
		var root = Directory.CreateTempSubdirectory("logbook-runtime-");
		try
		{
			var nodeDir = Directory.CreateDirectory(Path.Combine(root.FullName, "node-bin")).FullName;
			var nodeName = OperatingSystem.IsWindows() ? "node.exe" : "node";
			var nodePath = Path.Combine(nodeDir, nodeName);
			await File.WriteAllTextAsync(nodePath, string.Empty);

			var runtime = CodeModeRuntimeResolver.Resolve(name => name.Equals("PATH", StringComparison.OrdinalIgnoreCase) ? nodeDir : null);

			await Assert.That(runtime.Kind).IsEqualTo(CodeModeRuntimeKind.Node);
			await Assert.That(runtime.ExecutablePath).IsEqualTo(nodePath);
		}
		finally
		{
			root.Delete(recursive: true);
		}
	}

	[Test]
	public async Task Runtime_resolver_throws_actionable_error_when_neither_bun_nor_node_exists()
	{
		var root = Directory.CreateTempSubdirectory("logbook-runtime-");
		try
		{
			var ex = await Assert.That(() =>
				CodeModeRuntimeResolver.Resolve(name => name.Equals("PATH", StringComparison.OrdinalIgnoreCase) ? root.FullName : null))
				.Throws<CodeModeRuntimeNotFoundException>();

			await Assert.That(ex!.Message).Contains("bun");
			await Assert.That(ex.Message).Contains("node");
			await Assert.That(ex.Message).Contains("PATH");
		}
		finally
		{
			root.Delete(recursive: true);
		}
	}

	[Test]
	public async Task Runner_executes_async_await_and_promise_all_with_console_and_calls_diagnostics()
	{
		var script = """
			console.log("starting", 2);
			const [a, b] = await Promise.all([
				logbook.entities.show({ id: "A" }),
				logbook.entities.show({ id: "B" }),
			]);
			console.warn("done");
			return { items: [a.id, b.id], count: 2 };
			""";

		var result = await CodeModeSandboxRunner.ExecuteAsync(
			script,
			async (operation, args, ct) =>
			{
				await Task.Delay(10, ct);
				var id = args?["id"]?.GetValue<string>() ?? "";
				return new System.Text.Json.Nodes.JsonObject { ["op"] = operation, ["id"] = id };
			},
			cancellationToken: CancellationToken.None);

		await Assert.That(result.Ok).IsTrue();
		await Assert.That(result.Error).IsNull();
		await Assert.That(result.Value?["count"]?.GetValue<int>()).IsEqualTo(2);
		await Assert.That(result.Calls.Count).IsEqualTo(2);
		await Assert.That(result.Calls.All(c => c.Operation == "entities.show" && c.Ok && c.DurationMs >= 0)).IsTrue();
		await Assert.That(result.Console.Count).IsEqualTo(2);
		await Assert.That(result.Console[0].Level).IsEqualTo("log");
		await Assert.That(result.Console[0].Message).IsEqualTo("starting 2");
		await Assert.That(result.Console[1].Level).IsEqualTo("warn");
		await Assert.That(result.Console[1].Message).IsEqualTo("done");
	}

	[Test]
	public async Task Runner_executes_on_node_when_bun_is_unavailable_and_records_failed_calls_on_error()
	{
		var nodeRuntime = FindRuntimeExecutable(CodeModeRuntimeKind.Node);
		var script = """
			console.log("before");
			await logbook.entities.show({ id: "ok" });
			await logbook.entities.show({ id: "boom" });
			return "unreachable";
			""";

		var result = await CodeModeSandboxRunner.ExecuteAsync(
			script,
			(operation, args, _) =>
			{
				var id = args?["id"]?.GetValue<string>();
				if (id == "boom")
				{
					throw new InvalidOperationException("entity not found");
				}

				return Task.FromResult<System.Text.Json.Nodes.JsonNode?>(
					new System.Text.Json.Nodes.JsonObject { ["id"] = id });
			},
			new CodeModeExecutionOptions(RuntimeOverride: nodeRuntime),
			CancellationToken.None);

		await Assert.That(result.Ok).IsFalse();
		await Assert.That(result.Runtime).IsEqualTo(CodeModeRuntimeKind.Node);
		await Assert.That(result.Error).IsNotNull();
		await Assert.That(result.Error!.Message).Contains("entity not found");
		await Assert.That(result.Console.Count).IsEqualTo(1);
		await Assert.That(result.Console[0].Message).IsEqualTo("before");
		await Assert.That(result.Calls.Count).IsEqualTo(2);
		await Assert.That(result.Calls[0].Ok).IsTrue();
		await Assert.That(result.Calls[1].Ok).IsFalse();
		await Assert.That(result.Calls[1].Error).Contains("entity not found");
	}

	[Test]
	public async Task Runner_blocks_host_globals_and_module_imports_in_sandbox_on_bun_and_node()
	{
		var script = """
			let dynamicImportBlocked = false;
			try {
				await import("node:fs");
			} catch {
				dynamicImportBlocked = true;
			}

			return {
				process: typeof process,
				bun: typeof Bun,
				require: typeof require,
				fetch: typeof fetch,
				fs: typeof fs,
				globalProcess: typeof globalThis.process,
				globalBun: typeof globalThis.Bun,
				dynamicImportBlocked,
			};
			""";

		foreach (var kind in new[] { CodeModeRuntimeKind.Bun, CodeModeRuntimeKind.Node })
		{
			var runtime = FindRuntimeExecutable(kind);
			var result = await CodeModeSandboxRunner.ExecuteAsync(
				script,
				(_, _, _) => Task.FromResult<System.Text.Json.Nodes.JsonNode?>(null),
				new CodeModeExecutionOptions(RuntimeOverride: runtime),
				CancellationToken.None);

			await Assert.That(result.Ok).IsTrue();
			await Assert.That(result.Value?["process"]?.GetValue<string>()).IsEqualTo("undefined");
			await Assert.That(result.Value?["bun"]?.GetValue<string>()).IsEqualTo("undefined");
			await Assert.That(result.Value?["require"]?.GetValue<string>()).IsEqualTo("undefined");
			await Assert.That(result.Value?["fetch"]?.GetValue<string>()).IsEqualTo("undefined");
			await Assert.That(result.Value?["fs"]?.GetValue<string>()).IsEqualTo("undefined");
			await Assert.That(result.Value?["globalProcess"]?.GetValue<string>()).IsEqualTo("undefined");
			await Assert.That(result.Value?["globalBun"]?.GetValue<string>()).IsEqualTo("undefined");
			await Assert.That(result.Value?["dynamicImportBlocked"]?.GetValue<bool>()).IsTrue();
		}
	}

	[Test]
	public async Task Runner_clears_environment_variables_on_child_process()
	{
		const string secretKey = "CODE_MODE_TEST_SECRET";
		var previous = Environment.GetEnvironmentVariable(secretKey);
		Environment.SetEnvironmentVariable(secretKey, "top-secret-value");

		var root = Directory.CreateTempSubdirectory("logbook-env-");
		try
		{
			var bun = FindRuntimeExecutable(CodeModeRuntimeKind.Bun);
			var probePath = Path.Combine(root.FullName, "probe-env.sh");
			await File.WriteAllTextAsync(
				probePath,
				$$$"""
				#!/bin/sh
				exec "{{{bun.ExecutablePath}}}" -e 'const hasSecret = process.env.{{{secretKey}}} !== undefined; process.stdout.write(JSON.stringify({jsonrpc:"2.0",method:"complete",params:{ok:true,value:{hasSecret},console:[]}})+"\n");'
				""");
			if (!OperatingSystem.IsWindows())
			{
				File.SetUnixFileMode(
					probePath,
					UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
			}

			var result = await CodeModeSandboxRunner.ExecuteAsync(
				"return null;",
				(_, _, _) => Task.FromResult<System.Text.Json.Nodes.JsonNode?>(null),
				new CodeModeExecutionOptions(RuntimeOverride: new CodeModeRuntime(CodeModeRuntimeKind.Bun, probePath)),
				CancellationToken.None);

			await Assert.That(result.Ok).IsTrue();
			await Assert.That(result.Value?["hasSecret"]?.GetValue<bool>()).IsFalse();
		}
		finally
		{
			Environment.SetEnvironmentVariable(secretKey, previous);
			root.Delete(recursive: true);
		}
	}

	[Test]
	public async Task Runner_returns_runtime_not_found_error_when_neither_bun_nor_node_is_on_path()
	{
		var root = Directory.CreateTempSubdirectory("logbook-missing-runtime-");
		try
		{
			var result = await CodeModeSandboxRunner.ExecuteAsync(
				"return 1;",
				(_, _, _) => Task.FromResult<System.Text.Json.Nodes.JsonNode?>(null),
				new CodeModeExecutionOptions(
					GetEnvironmentVariable: name => name.Equals("PATH", StringComparison.OrdinalIgnoreCase) ? root.FullName : null),
				CancellationToken.None);

			await Assert.That(result.Ok).IsFalse();
			await Assert.That(result.Runtime).IsNull();
			await Assert.That(result.Error).IsNotNull();
			await Assert.That(result.Error!.Code).IsEqualTo("runtime_not_found");
			await Assert.That(result.Error.Message).Contains("bun");
			await Assert.That(result.Error.Message).Contains("node");
		}
		finally
		{
			root.Delete(recursive: true);
		}
	}

	[Test]
	public async Task Runner_enforces_timeout_bounds_and_kills_timed_out_scripts_with_partial_calls()
	{
		await Assert.That(async () => await CodeModeSandboxRunner.ExecuteAsync(
			"return 1;",
			(_, _, _) => Task.FromResult<System.Text.Json.Nodes.JsonNode?>(null),
			new CodeModeExecutionOptions(Timeout: TimeSpan.FromSeconds(121)),
			CancellationToken.None)).Throws<ArgumentOutOfRangeException>();

		var asyncHangScript = """
			await logbook.entities.show({ id: "before-hang" });
			await new Promise(() => {});
			""";

		var asyncResult = await CodeModeSandboxRunner.ExecuteAsync(
			asyncHangScript,
			(_, _, _) => Task.FromResult<System.Text.Json.Nodes.JsonNode?>(
				new System.Text.Json.Nodes.JsonObject { ["ok"] = true }),
			new CodeModeExecutionOptions(Timeout: TimeSpan.FromMilliseconds(250)),
			CancellationToken.None);

		await Assert.That(asyncResult.Ok).IsFalse();
		await Assert.That(asyncResult.Error).IsNotNull();
		await Assert.That(asyncResult.Error!.Code).IsEqualTo("timeout");
		await Assert.That(asyncResult.Calls.Count).IsEqualTo(1);
		await Assert.That(asyncResult.Calls[0].Operation).IsEqualTo("entities.show");
		await Assert.That(asyncResult.Calls[0].Ok).IsTrue();

		var syncLoopResult = await CodeModeSandboxRunner.ExecuteAsync(
			"while (true) {}",
			(_, _, _) => Task.FromResult<System.Text.Json.Nodes.JsonNode?>(null),
			new CodeModeExecutionOptions(Timeout: TimeSpan.FromMilliseconds(250)),
			CancellationToken.None);

		await Assert.That(syncLoopResult.Ok).IsFalse();
		await Assert.That(syncLoopResult.Error).IsNotNull();
		await Assert.That(syncLoopResult.Error!.Code).IsEqualTo("timeout");
	}

	[Test]
	public async Task Runner_enforces_100_call_cap_per_script()
	{
		var script = """
			for (let i = 0; i < 101; i++) {
				await logbook.entities.show({ i });
			}
			return "done";
			""";

		var result = await CodeModeSandboxRunner.ExecuteAsync(
			script,
			(_, args, _) => Task.FromResult<System.Text.Json.Nodes.JsonNode?>(
				new System.Text.Json.Nodes.JsonObject { ["i"] = args?["i"]?.GetValue<int>() ?? 0 }),
			cancellationToken: CancellationToken.None);

		await Assert.That(result.Ok).IsFalse();
		await Assert.That(result.Error).IsNotNull();
		await Assert.That(result.Error!.Code).IsEqualTo("call_limit_exceeded");
		await Assert.That(result.Calls.Count).IsEqualTo(101);
		await Assert.That(result.Calls.Count(c => c.Ok)).IsEqualTo(100);
		await Assert.That(result.Calls[^1].Ok).IsFalse();
	}

	[Test]
	public async Task Runner_enforces_ipc_payload_cap_in_both_directions()
	{
		var oversizedOutput = await CodeModeSandboxRunner.ExecuteAsync(
			"return 'x'.repeat(8192);",
			(_, _, _) => Task.FromResult<System.Text.Json.Nodes.JsonNode?>(null),
			new CodeModeExecutionOptions(MaxPayloadBytes: 2048),
			CancellationToken.None);

		await Assert.That(oversizedOutput.Ok).IsFalse();
		await Assert.That(oversizedOutput.Error).IsNotNull();
		await Assert.That(oversizedOutput.Error!.Code).IsEqualTo("payload_limit_exceeded");

		var oversizedHostResponse = await CodeModeSandboxRunner.ExecuteAsync(
			"return await logbook.entities.show({});",
			(_, _, _) => Task.FromResult<System.Text.Json.Nodes.JsonNode?>(
				new System.Text.Json.Nodes.JsonObject { ["body"] = new string('y', 8192) }),
			new CodeModeExecutionOptions(MaxPayloadBytes: 2048),
			CancellationToken.None);

		await Assert.That(oversizedHostResponse.Ok).IsFalse();
		await Assert.That(oversizedHostResponse.Error).IsNotNull();
		await Assert.That(oversizedHostResponse.Error!.Code).IsEqualTo("payload_limit_exceeded");
	}

	[Test]
	public async Task Runner_returns_structured_error_immediately_for_unserializable_return_value()
	{
		var script = """
			console.log("before circular");
			const x = {};
			x.self = x;
			return x;
			""";

		var sw = System.Diagnostics.Stopwatch.StartNew();
		var result = await CodeModeSandboxRunner.ExecuteAsync(
			script,
			(_, _, _) => Task.FromResult<System.Text.Json.Nodes.JsonNode?>(null),
			new CodeModeExecutionOptions(Timeout: TimeSpan.FromSeconds(5)),
			CancellationToken.None);
		sw.Stop();

		await Assert.That(result.Ok).IsFalse();
		await Assert.That(result.Error).IsNotNull();
		await Assert.That(result.Error!.Code).IsEqualTo("script_error");
		await Assert.That(result.Error.Message).Contains("serialize");
		await Assert.That(result.Console.Count).IsEqualTo(1);
		await Assert.That(result.Console[0].Message).IsEqualTo("before circular");
		await Assert.That(sw.Elapsed).IsLessThan(TimeSpan.FromSeconds(3));
	}

	[Test]
	public async Task Runner_cancels_and_awaits_unawaited_host_calls_on_normal_completion()
	{
		var handlerStarted = false;
		var handlerCancelled = false;
		var handlerFinished = false;

		var script = """
			logbook.entities.show({ id: "slow-unawaited" });
			return "done";
			""";

		var result = await CodeModeSandboxRunner.ExecuteAsync(
			script,
			async (_, _, ct) =>
			{
				handlerStarted = true;
				try
				{
					await Task.Delay(TimeSpan.FromSeconds(10), ct);
					return new System.Text.Json.Nodes.JsonObject { ["ok"] = true };
				}
				catch (OperationCanceledException)
				{
					handlerCancelled = true;
					throw;
				}
				finally
				{
					handlerFinished = true;
				}
			},
			new CodeModeExecutionOptions(Timeout: TimeSpan.FromSeconds(5)),
			CancellationToken.None);

		await Assert.That(result.Ok).IsTrue();
		await Assert.That(result.Error).IsNull();
		await Assert.That(result.Value?.GetValue<string>()).IsEqualTo("done");
		await Assert.That(handlerStarted).IsTrue();
		await Assert.That(handlerCancelled).IsTrue();
		await Assert.That(handlerFinished).IsTrue();
	}

	private static CodeModeRuntime FindRuntimeExecutable(CodeModeRuntimeKind kind)
	{
		var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
		var name = kind == CodeModeRuntimeKind.Bun
			? (OperatingSystem.IsWindows() ? "bun.exe" : "bun")
			: (OperatingSystem.IsWindows() ? "node.exe" : "node");

		foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
		{
			var candidate = Path.Combine(dir.Trim('"'), name);
			if (File.Exists(candidate))
			{
				return new CodeModeRuntime(kind, candidate);
			}
		}

		throw new InvalidOperationException($"Expected {kind} runtime on PATH for test.");
	}
}
