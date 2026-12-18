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
	public async Task Runtime_resolver_supports_windows_cmd_and_bat_shims_and_prefers_exe_in_same_directory()
	{
		var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
		{
			Path.Combine(@"C:\Program Files\Bun", "bun.cmd"),
			Path.Combine(@"C:\Program Files\Bun", "bun.exe"),
			Path.Combine(@"C:\Shims", "node.bat"),
		};

		var resolvedBun = CodeModeRuntimeResolver.TryResolveFromPath(
			"\"C:\\Program Files\\Bun\";\"C:\\Shims\"",
			isWindows: true,
			pathSeparator: ';',
			existing.Contains,
			out var bunRuntime);

		await Assert.That(resolvedBun).IsTrue();
		await Assert.That(bunRuntime.Kind).IsEqualTo(CodeModeRuntimeKind.Bun);
		await Assert.That(bunRuntime.ExecutablePath).IsEqualTo(Path.Combine(@"C:\Program Files\Bun", "bun.exe"));

		var shimOnly = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
		{
			Path.Combine(@"C:\Shims", "bun.cmd"),
			Path.Combine(@"C:\Node", "node.bat"),
		};

		var resolvedBunShim = CodeModeRuntimeResolver.TryResolveFromPath(
			" \"C:\\Shims\" ; \"C:\\Node\" ",
			isWindows: true,
			pathSeparator: ';',
			shimOnly.Contains,
			out var bunShimRuntime);

		await Assert.That(resolvedBunShim).IsTrue();
		await Assert.That(bunShimRuntime.Kind).IsEqualTo(CodeModeRuntimeKind.Bun);
		await Assert.That(bunShimRuntime.ExecutablePath).IsEqualTo(Path.Combine(@"C:\Shims", "bun.cmd"));

		var nodeOnly = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
		{
			Path.Combine(@"C:\Node", "node.bat"),
		};

		var resolvedNodeShim = CodeModeRuntimeResolver.TryResolveFromPath(
			@"C:\Node",
			isWindows: true,
			pathSeparator: ';',
			nodeOnly.Contains,
			out var nodeShimRuntime);

		await Assert.That(resolvedNodeShim).IsTrue();
		await Assert.That(nodeShimRuntime.Kind).IsEqualTo(CodeModeRuntimeKind.Node);
		await Assert.That(nodeShimRuntime.ExecutablePath).IsEqualTo(Path.Combine(@"C:\Node", "node.bat"));
	}

	[Test]
	[Arguments(@"C:\Users\Jane Doe\shims\bun.cmd")]
	[Arguments(@"C:\Users\Jane Doe (x86)\shims\node.bat")]
	public async Task Probe_start_info_wraps_windows_cmd_and_bat_shims_via_comspec(string shimPath)
	{
		var withComSpec = CodeModeSandboxRunner.CreateProbeStartInfo(
			shimPath,
			isWindows: true,
			name => name.Equals("ComSpec", StringComparison.OrdinalIgnoreCase) ? @"C:\Windows\System32\cmd.exe" : null);

		await Assert.That(withComSpec.FileName).IsEqualTo(@"C:\Windows\System32\cmd.exe");
		await Assert.That(withComSpec.UseShellExecute).IsFalse();
		await Assert.That(withComSpec.CreateNoWindow).IsTrue();
		await Assert.That(withComSpec.RedirectStandardInput).IsTrue();
		await Assert.That(withComSpec.ArgumentList).IsEmpty();
		await Assert.That(withComSpec.Arguments).IsEqualTo(
			$"/d /s /c \"\"{shimPath}\" -e \"process.stdout.write(process.execPath)\"\"");

		var withoutComSpec = CodeModeSandboxRunner.CreateProbeStartInfo(
			shimPath,
			isWindows: true,
			_ => null);

		await Assert.That(withoutComSpec.FileName).IsEqualTo("cmd.exe");

		var directExe = CodeModeSandboxRunner.CreateProbeStartInfo(
			@"C:\Users\Jane Doe\.bun\bin\bun.exe",
			isWindows: true,
			name => name.Equals("ComSpec", StringComparison.OrdinalIgnoreCase) ? @"C:\Windows\System32\cmd.exe" : null);

		await Assert.That(directExe.FileName).IsEqualTo(@"C:\Users\Jane Doe\.bun\bin\bun.exe");
		await Assert.That(directExe.Arguments).IsEmpty();
		await Assert.That(directExe.ArgumentList).IsEquivalentTo(["-e", "process.stdout.write(process.execPath)"]);
	}

	[Test]
	public async Task Child_start_info_uses_temp_harness_file_and_minimal_safe_env_for_windows_batch_fallback()
	{
		var fakeEnv = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
		{
			["SystemRoot"] = @"C:\Windows",
			["ComSpec"] = @"C:\Windows\System32\cmd.exe",
			["PATH"] = @"C:\Windows\System32;C:\Users\Jane Doe\.bun\bin",
			["PATHEXT"] = ".COM;.EXE;.BAT;.CMD",
			["WINDIR"] = @"C:\Windows",
			["CODE_MODE_TEST_SECRET"] = "top-secret-value",
			["GITHUB_TOKEN"] = "ghp_secret",
		};

		var shimPath = @"C:\Users\Jane Doe\shims\bun.cmd";
		var harnessPath = @"C:\Users\Jane Doe\AppData\Local\Temp\agent-logbook-code-mode-test.cjs";
		var batchInfo = CodeModeSandboxRunner.CreateChildStartInfo(
			shimPath,
			harnessPath,
			isWindows: true,
			name => fakeEnv.GetValueOrDefault(name));

		await Assert.That(batchInfo.FileName).IsEqualTo(@"C:\Windows\System32\cmd.exe");
		await Assert.That(batchInfo.ArgumentList).IsEmpty();
		await Assert.That(batchInfo.Arguments).IsEqualTo($"/d /s /c \"\"{shimPath}\" \"{harnessPath}\"\"");
		await Assert.That(batchInfo.Arguments).DoesNotContain("\n");
		await Assert.That(batchInfo.Environment["SystemRoot"]).IsEqualTo(@"C:\Windows");
		await Assert.That(batchInfo.Environment["ComSpec"]).IsEqualTo(@"C:\Windows\System32\cmd.exe");
		await Assert.That(batchInfo.Environment["PATH"]).IsEqualTo(@"C:\Windows\System32;C:\Users\Jane Doe\.bun\bin");
		await Assert.That(batchInfo.Environment["PATHEXT"]).IsEqualTo(".COM;.EXE;.BAT;.CMD");
		await Assert.That(batchInfo.Environment["WINDIR"]).IsEqualTo(@"C:\Windows");
		await Assert.That(batchInfo.Environment.ContainsKey("CODE_MODE_TEST_SECRET")).IsFalse();
		await Assert.That(batchInfo.Environment.ContainsKey("GITHUB_TOKEN")).IsFalse();

		var exeInfo = CodeModeSandboxRunner.CreateChildStartInfo(
			@"C:\Users\Jane Doe\.bun\bin\bun.exe",
			harnessFilePath: null,
			isWindows: true,
			name => fakeEnv.GetValueOrDefault(name));

		await Assert.That(exeInfo.FileName).IsEqualTo(@"C:\Users\Jane Doe\.bun\bin\bun.exe");
		await Assert.That(exeInfo.ArgumentList).IsEquivalentTo(["-e", CodeModeHarness.Script]);
		await Assert.That(exeInfo.Environment["SystemRoot"]).IsEqualTo(@"C:\Windows");
		await Assert.That(exeInfo.Environment.ContainsKey("PATH")).IsFalse();
		await Assert.That(exeInfo.Environment.ContainsKey("CODE_MODE_TEST_SECRET")).IsFalse();

		var unixInfo = CodeModeSandboxRunner.CreateChildStartInfo(
			"/usr/local/bin/bun",
			harnessFilePath: null,
			isWindows: false,
			name => fakeEnv.GetValueOrDefault(name));

		await Assert.That(unixInfo.FileName).IsEqualTo("/usr/local/bin/bun");
		await Assert.That(unixInfo.ArgumentList).IsEquivalentTo(["-e", CodeModeHarness.Script]);
		await Assert.That(unixInfo.Environment.Count).IsEqualTo(0);
	}

	[Test]
	public async Task Resolved_executable_parser_handles_windows_batch_output_and_rejects_batch_targets()
	{
		var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
		{
			@"C:\Program Files\nodejs\node.exe",
			@"C:\Shims\node.cmd",
		};

		var parsedMultiLine = CodeModeSandboxRunner.TryParseResolvedExecutablePath(
			"\uFEFFC:\\Users\\dev>node -e \"...\"\r\nC:\\Program Files\\nodejs\\node.exe\r\n",
			isWindows: true,
			existing.Contains,
			out var resolved);

		await Assert.That(parsedMultiLine).IsTrue();
		await Assert.That(resolved).IsEqualTo(@"C:\Program Files\nodejs\node.exe");

		var rejectedBatch = CodeModeSandboxRunner.TryParseResolvedExecutablePath(
			@"C:\Shims\node.cmd",
			isWindows: true,
			existing.Contains,
			out _);

		await Assert.That(rejectedBatch).IsFalse();

		var rejectedMissing = CodeModeSandboxRunner.TryParseResolvedExecutablePath(
			@"C:\Missing\node.exe",
			isWindows: true,
			existing.Contains,
			out _);

		await Assert.That(rejectedMissing).IsFalse();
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
			var probeScriptPath = Path.Combine(root.FullName, "probe-env.cjs");
			await File.WriteAllTextAsync(
				probeScriptPath,
				$$"""
				const hasSecret = process.env.{{secretKey}} !== undefined;
				process.stdout.write(JSON.stringify({
				  jsonrpc: "2.0",
				  method: "complete",
				  params: { ok: true, value: { hasSecret }, console: [] },
				}) + "\n");
				""");

			string probePath;
			if (OperatingSystem.IsWindows())
			{
				probePath = Path.Combine(root.FullName, "probe-env.cmd");
				await File.WriteAllTextAsync(
					probePath,
					$"@echo off\r\ncall \"{bun.ExecutablePath}\" \"{probeScriptPath}\"\r\n");
			}
			else
			{
				probePath = Path.Combine(root.FullName, "probe-env.sh");
				await File.WriteAllTextAsync(
					probePath,
					$"#!/bin/sh\nexec \"{bun.ExecutablePath}\" \"{probeScriptPath}\"\n");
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
	public async Task Runner_executes_scripts_through_bun_shim_and_fallback_wrapper()
	{
		var root = Directory.CreateTempSubdirectory("logbook-shim-");
		try
		{
			var bun = FindRuntimeExecutable(CodeModeRuntimeKind.Bun);
			string bunShimPath;
			string customWrapperPath;

			if (OperatingSystem.IsWindows())
			{
				bunShimPath = Path.Combine(root.FullName, "bun.cmd");
				customWrapperPath = Path.Combine(root.FullName, "custom-runner.cmd");
				var batchBody = $"@echo off\r\ncall \"{bun.ExecutablePath}\" %*\r\n";
				await File.WriteAllTextAsync(bunShimPath, batchBody);
				await File.WriteAllTextAsync(customWrapperPath, batchBody);
			}
			else
			{
				bunShimPath = Path.Combine(root.FullName, "bun");
				customWrapperPath = Path.Combine(root.FullName, "custom-runner.sh");
				var shellBody = $"#!/bin/sh\nexec \"{bun.ExecutablePath}\" \"$@\"\n";
				await File.WriteAllTextAsync(bunShimPath, shellBody);
				await File.WriteAllTextAsync(customWrapperPath, shellBody);
				var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
				File.SetUnixFileMode(bunShimPath, mode);
				File.SetUnixFileMode(customWrapperPath, mode);
			}

			var shimResult = await CodeModeSandboxRunner.ExecuteAsync(
				"const r = await logbook.entities.show({ id: 'shim' }); return { answer: 40 + 2, id: r.id };",
				(_, args, _) => Task.FromResult<System.Text.Json.Nodes.JsonNode?>(
					new System.Text.Json.Nodes.JsonObject { ["id"] = args?["id"]?.GetValue<string>() }),
				new CodeModeExecutionOptions(RuntimeOverride: new CodeModeRuntime(CodeModeRuntimeKind.Bun, bunShimPath)),
				CancellationToken.None);

			await Assert.That(shimResult.Ok).IsTrue();
			await Assert.That(shimResult.Value?["answer"]?.GetValue<int>()).IsEqualTo(42);
			await Assert.That(shimResult.Value?["id"]?.GetValue<string>()).IsEqualTo("shim");

			var fallbackResult = await CodeModeSandboxRunner.ExecuteAsync(
				"const r = await logbook.entities.show({ id: 'fallback' }); return { answer: 20 + 1, id: r.id };",
				(_, args, _) => Task.FromResult<System.Text.Json.Nodes.JsonNode?>(
					new System.Text.Json.Nodes.JsonObject { ["id"] = args?["id"]?.GetValue<string>() }),
				new CodeModeExecutionOptions(RuntimeOverride: new CodeModeRuntime(CodeModeRuntimeKind.Bun, customWrapperPath)),
				CancellationToken.None);

			await Assert.That(fallbackResult.Ok).IsTrue();
			await Assert.That(fallbackResult.Value?["answer"]?.GetValue<int>()).IsEqualTo(21);
			await Assert.That(fallbackResult.Value?["id"]?.GetValue<string>()).IsEqualTo("fallback");
		}
		finally
		{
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
		var path = Environment.GetEnvironmentVariable("PATH") ?? Environment.GetEnvironmentVariable("Path") ?? string.Empty;
		string[] names = kind == CodeModeRuntimeKind.Bun
			? (OperatingSystem.IsWindows() ? ["bun.exe", "bun.cmd", "bun.bat"] : ["bun"])
			: (OperatingSystem.IsWindows() ? ["node.exe", "node.cmd", "node.bat"] : ["node"]);

		foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
		{
			var cleanDir = dir.Trim().Trim('"').Trim();
			if (cleanDir.Length == 0)
			{
				continue;
			}

			foreach (var name in names)
			{
				var candidate = Path.Combine(cleanDir, name);
				if (File.Exists(candidate))
				{
					return new CodeModeRuntime(kind, candidate);
				}
			}
		}

		throw new InvalidOperationException($"Expected {kind} runtime on PATH for test.");
	}
}
