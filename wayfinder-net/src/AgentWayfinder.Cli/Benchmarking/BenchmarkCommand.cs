using System.CommandLine;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using AgentWayfinder.Cli.Infrastructure;
using AgentWayfinder.Core.Benchmarking;
using AgentWayfinder.Core.Storage;

namespace AgentWayfinder.Cli.Benchmarking;

internal static class BenchmarkCommand
{
	public static Command Build()
	{
		var workspaceArg = new Argument<string?>("workspace")
		{
			Description = "Optional existing workspace to benchmark",
			DefaultValueFactory = _ => null,
		};
		var sourceFilesOption = new Option<int>("--source-files")
		{
			Description = "Generated source file count",
			DefaultValueFactory = _ => CorpusGenerator.DefaultCorpusSpec.SourceFiles,
		};
		var exactScaleOption = new Option<bool>("--exact-scale")
		{
			Description = "Generate and validate the exact-scale acceptance corpus (N * 100 nodes, N * 200 edges)",
			DefaultValueFactory = _ => false,
		};
		var runsOption = new Option<int>("--runs")
		{
			Description = "Number of benchmark runs",
			DefaultValueFactory = _ => 1,
		};
		var ftsOption = new Option<bool>("--fts")
		{
			Description = "Enable node lexical index in benchmark storage",
			DefaultValueFactory = _ => true,
		};
		var storageOptions = CliStorageOptions.Create();
		var formatOption = new Option<string>("--format")
		{
			Description = "Output format (text or json)",
			DefaultValueFactory = _ => "text",
		};
		var internalSampleOption = new Option<bool>("--internal-sample")
		{
			Description = "Run a single isolated benchmark sample in the current process",
			DefaultValueFactory = _ => false,
			Hidden = true,
		};

		var command = new Command("benchmark", "Run exact-scale or workspace benchmarks");
		command.Arguments.Add(workspaceArg);
		command.Options.Add(sourceFilesOption);
		command.Options.Add(exactScaleOption);
		command.Options.Add(runsOption);
		command.Options.Add(ftsOption);
		storageOptions.AddTo(command);
		command.Options.Add(formatOption);
		command.Options.Add(internalSampleOption);

		command.SetAction(async (parseResult, cancellationToken) =>
		{
			try
			{
				var workspaceArgValue = parseResult.GetValue(workspaceArg);
				var sourceFiles = parseResult.GetValue(sourceFilesOption);
				var exactScale = parseResult.GetValue(exactScaleOption);
				var runCount = parseResult.GetValue(runsOption);
				var ftsEnabled = parseResult.GetValue(ftsOption);
				var storageSelection = storageOptions.Bind(parseResult);
				var format = parseResult.GetValue(formatOption) ?? "text";
				var internalSample = parseResult.GetValue(internalSampleOption);

				if (runCount <= 0)
				{
					Console.Error.WriteLine("benchmark run count must be positive");
					return 2;
				}
				if (exactScale && !string.IsNullOrWhiteSpace(workspaceArgValue))
				{
					Console.Error.WriteLine("benchmark exact-scale mode does not accept a workspace argument");
					return 2;
				}

				var runs = new List<BenchmarkRun>(runCount);
				Snapshot lastSnapshot = default;

				if (exactScale && !internalSample)
				{
					_ = WayfinderRuntime.CreateBenchmarkStoreFactory(Directory.GetCurrentDirectory(), storageSelection);
					for (var i = 0; i < runCount; i++)
					{
						Console.Error.WriteLine(string.Create(
							CultureInfo.InvariantCulture,
							$"Benchmark run {i + 1}/{runCount}: starting isolated sample ({sourceFiles} source files, fts={ftsEnabled})"));
						var (run, snapshot) = await RunIsolatedSampleAsync(
							sourceFiles,
							ftsEnabled,
							storageSelection,
							cancellationToken).ConfigureAwait(false);
						runs.Add(run);
						lastSnapshot = snapshot;
					}
				}
				else
				{
					var (workspaceRoot, corpus, ownsWorkspace) = PrepareCorpus(workspaceArgValue, sourceFiles);
					var stateDirectory = Path.Combine(Path.GetTempPath(), $"wayfinder-net-bench-state-{Guid.NewGuid():N}");
					Directory.CreateDirectory(stateDirectory);

					var updateSourcePath = Path.Combine(workspaceRoot, corpus.UpdatePath.Replace('/', Path.DirectorySeparatorChar));
					var baselineBytes = await File.ReadAllBytesAsync(updateSourcePath, cancellationToken).ConfigureAwait(false);

					try
					{
						var registry = WayfinderRuntime.CreateDefaultRegistry();
						var discoverer = WayfinderRuntime.CreateDiscoverer();

						for (var i = 0; i < runCount; i++)
						{
							if (i > 0)
							{
								await File.WriteAllBytesAsync(updateSourcePath, baselineBytes, cancellationToken).ConfigureAwait(false);
							}
							var dbPath = ResolveBenchmarkDatabasePath(storageSelection.DatabasePath, runCount, stateDirectory, i);
							await using var storageScope = WayfinderRuntime.CreateBenchmarkRunScope(workspaceRoot, storageSelection);
							var runner = new BenchmarkRunner(
								storageScope.StoreFactory,
								registry,
								discoverer);
							var sample = await runner.RunSampleAsync(
								new BenchmarkRunRequest
								{
									WorkspaceRoot = workspaceRoot,
									DatabasePath = dbPath,
									Corpus = corpus,
									FtsEnabled = ftsEnabled,
									ValidateSnapshot = i == 0,
									MeasureStorageBytesAsync = storageScope.MeasureStorageBytesAsync,
								},
								cancellationToken).ConfigureAwait(false);
							runs.Add(sample.Run);
							lastSnapshot = sample.Snapshot;
						}
					}
					finally
					{
						if (!ownsWorkspace && File.Exists(updateSourcePath))
						{
							await File.WriteAllBytesAsync(updateSourcePath, baselineBytes, CancellationToken.None).ConfigureAwait(false);
						}
						TryDeleteDirectory(stateDirectory);
						if (ownsWorkspace)
						{
							TryDeleteDirectory(workspaceRoot);
						}
					}
				}

				var validationPassed = true;
				string? validationError = null;
				if (!internalSample)
				{
					try
					{
						if (exactScale)
						{
							BenchmarkLimits.ValidateExactScaleReport(runs, runs[0].SourceFiles);
						}
						else
						{
							BenchmarkLimits.ValidateReport(runs, runs[0].SourceFiles);
						}
					}
					catch (InvalidOperationException ex)
					{
						validationPassed = false;
						validationError = ex.Message;
					}
				}

				var report = BuildReport(exactScale, ftsEnabled, lastSnapshot, runs, validationPassed, validationError);
				if (string.Equals(format, "json", StringComparison.OrdinalIgnoreCase))
				{
					Console.WriteLine(JsonSerializer.Serialize(report, CliJsonContext.Default.BenchmarkReportOutput));
				}
				else
				{
					WriteTextReport(report);
				}

				return validationPassed ? 0 : 1;
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				throw;
			}
#pragma warning disable CA1031 // CLI command boundary renders structured errors and exit codes.
			catch (Exception ex)
#pragma warning restore CA1031
			{
				return CliOutput.WriteError(Console.Error, ex);
			}
		});

		return command;
	}

	private static string ResolveBenchmarkDatabasePath(
		string? configuredDatabasePath,
		int runCount,
		string stateDirectory,
		int runIndex)
	{
		if (!string.IsNullOrWhiteSpace(configuredDatabasePath) && runCount == 1)
		{
			return string.Equals(configuredDatabasePath, ":memory:", StringComparison.Ordinal)
				? ":memory:"
				: Path.GetFullPath(configuredDatabasePath);
		}

		return Path.Combine(stateDirectory, string.Create(CultureInfo.InvariantCulture, $"benchmark-{runIndex + 1}.db"));
	}

	private static (string WorkspaceRoot, Corpus Corpus, bool OwnsWorkspace) PrepareCorpus(string? workspaceArg, int sourceFiles)
	{
		if (!string.IsNullOrWhiteSpace(workspaceArg))
		{
			var workspaceRoot = Path.GetFullPath(workspaceArg);
			var discovery = WayfinderRuntime.CreateDiscoverer().Discover(workspaceRoot);
			if (discovery.Sources.Count == 0)
			{
				throw new InvalidOperationException("benchmark workspace has no supported source files");
			}
			var first = discovery.Sources[0];
			var corpus = new Corpus(
				discovery.Sources.Count,
				0,
				0,
				0,
				0,
				first.Path,
				first.Path,
				first.ProjectId,
				first.Path,
				first.Path);
			return (workspaceRoot, corpus, false);
		}

		var tempWorkspace = Path.Combine(Path.GetTempPath(), $"wayfinder-net-corpus-{Guid.NewGuid():N}");
		Directory.CreateDirectory(tempWorkspace);
		var spec = CorpusGenerator.ExactScaleCorpusSpec(sourceFiles);
		var generated = CorpusGenerator.GenerateCorpus(tempWorkspace, spec);
		return (tempWorkspace, generated, true);
	}

	private static async ValueTask<(BenchmarkRun Run, Snapshot Snapshot)> RunIsolatedSampleAsync(
		int sourceFiles,
		bool ftsEnabled,
		CliStorageSelection storageSelection,
		CancellationToken cancellationToken)
	{
		var processPath = Environment.ProcessPath
			?? throw new InvalidOperationException("unable to determine current executable path");

		var startInfo = new ProcessStartInfo
		{
			FileName = processPath,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			UseShellExecute = false,
		};

		// When launched via `dotnet wayfinder.dll`, pass the entry assembly first.
		var fileName = Path.GetFileNameWithoutExtension(processPath);
		if (string.Equals(fileName, "dotnet", StringComparison.OrdinalIgnoreCase))
		{
			var entryPath = Path.Combine(AppContext.BaseDirectory, "wayfinder.dll");
			startInfo.ArgumentList.Add(entryPath);
		}

		startInfo.ArgumentList.Add("benchmark");
		startInfo.ArgumentList.Add("--format");
		startInfo.ArgumentList.Add("json");
		startInfo.ArgumentList.Add("--source-files");
		startInfo.ArgumentList.Add(sourceFiles.ToString(CultureInfo.InvariantCulture));
		startInfo.ArgumentList.Add("--runs");
		startInfo.ArgumentList.Add("1");
		startInfo.ArgumentList.Add("--fts");
		startInfo.ArgumentList.Add(ftsEnabled ? "true" : "false");
		CliStorageOptions.AppendArguments(startInfo.ArgumentList, storageSelection, resolveDatabasePath: true);
		startInfo.ArgumentList.Add("--internal-sample");

		using var process = Process.Start(startInfo)
			?? throw new InvalidOperationException("failed to start isolated benchmark process");

		var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
		var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);

		await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
		var stdout = await stdoutTask.ConfigureAwait(false);
		var stderr = await stderrTask.ConfigureAwait(false);

		if (!string.IsNullOrWhiteSpace(stderr))
		{
			Console.Error.Write(stderr);
		}
		if (process.ExitCode != 0)
		{
			throw new InvalidOperationException($"isolated benchmark process failed with exit code {process.ExitCode}: {stderr}");
		}

		var report = JsonSerializer.Deserialize(stdout, CliJsonContext.Default.BenchmarkReportOutput)
			?? throw new InvalidOperationException("isolated benchmark process returned empty report");
		if (report.Runs.Count != 1)
		{
			throw new InvalidOperationException($"isolated benchmark returned {report.Runs.Count} runs, expected 1");
		}

		var dto = report.Runs[0];
		var run = new BenchmarkRun(
			dto.NodeFtsEnabled,
			FromDtos(dto.Measurements),
			FromDtos(dto.PhaseMeasurements),
			FromDtos(dto.ResolverMeasurements),
			FromDtos(dto.StorageWriteMeasurements),
			dto.SourceFiles,
			dto.NodeCount,
			dto.EdgeCount,
			dto.ExtractionWorkers,
			dto.SourceQueueCapacity,
			dto.ContributionQueueHighWater,
			dto.ContributionQueueCapacity,
			dto.ContributionBatchRows,
			dto.ContributionBatchBytes,
			dto.ContributionBatchSources,
			dto.ResolverPageSize,
			dto.WorkspaceFactBatchRows,
			dto.WorkspaceFactBatchBytes,
			dto.PeakRssBytes,
			dto.RetainedHeapBytes,
			dto.DatabaseBytes,
			dto.OutputChecksum);

		var snapshot = new Snapshot(string.Empty, report.GraphVersion, report.PublishedAt);
		return (run, snapshot);
	}

	private static BenchmarkReportOutput BuildReport(
		bool exactScale,
		bool ftsEnabled,
		Snapshot snapshot,
		List<BenchmarkRun> runs,
		bool validationPassed,
		string? validationError)
	{
		var rssValues = runs.Select(static r => r.PeakRssBytes).Order().ToArray();
		var heapValues = runs.Select(static r => r.RetainedHeapBytes).Order().ToArray();
		var dbValues = runs.Select(static r => r.DatabaseBytes).Order().ToArray();
		var mid = runs.Count / 2;

		var runDtos = new BenchmarkRunDto[runs.Count];
		for (var i = 0; i < runs.Count; i++)
		{
			var r = runs[i];
			runDtos[i] = new BenchmarkRunDto(
				r.NodeFtsEnabled,
				ToDtos(r.Measurements),
				ToDtos(r.PhaseMeasurements),
				ToDtos(r.ResolverMeasurements),
				ToDtos(r.StorageWriteMeasurements),
				r.SourceFiles,
				r.NodeCount,
				r.EdgeCount,
				r.ExtractionWorkers,
				r.SourceQueueCapacity,
				r.ContributionQueueHighWater,
				r.ContributionQueueCapacity,
				r.ContributionBatchRows,
				r.ContributionBatchBytes,
				r.ContributionBatchSources,
				r.ResolverPageSize,
				r.WorkspaceFactBatchRows,
				r.WorkspaceFactBatchBytes,
				r.PeakRssBytes,
				r.RetainedHeapBytes,
				r.DatabaseBytes,
				r.OutputChecksum);
		}

		return new BenchmarkReportOutput(
			exactScale,
			ftsEnabled,
			runs[0].SourceFiles,
			runs.Count,
			snapshot.Version,
			snapshot.PublishedAt,
			ToDtos(BenchmarkLimits.Medians(runs)),
			ToDtos(BenchmarkLimits.PhaseMedians(runs)),
			ToDtos(BenchmarkLimits.ResolverMedians(runs)),
			ToDtos(BenchmarkLimits.StorageWriteMedians(runs)),
			rssValues[mid],
			heapValues[mid],
			dbValues[mid],
			runs[0].OutputChecksum,
			validationPassed,
			validationError,
			runDtos);
	}

	private static BenchmarkMeasurementDto[] ToDtos(IReadOnlyList<BenchmarkMeasurement> measurements)
	{
		var result = new BenchmarkMeasurementDto[measurements.Count];
		for (var i = 0; i < measurements.Count; i++)
		{
			var m = measurements[i];
			result[i] = new BenchmarkMeasurementDto(m.Name, m.Duration.TotalMilliseconds, m.NotApplicable);
		}
		return result;
	}

	private static BenchmarkMeasurement[] FromDtos(IReadOnlyList<BenchmarkMeasurementDto> dtos)
	{
		var result = new BenchmarkMeasurement[dtos.Count];
		for (var i = 0; i < dtos.Count; i++)
		{
			var d = dtos[i];
			result[i] = new BenchmarkMeasurement(d.Name, TimeSpan.FromMilliseconds(d.DurationMs), d.NotApplicable);
		}
		return result;
	}

	private static void WriteTextReport(BenchmarkReportOutput report)
	{
		Console.WriteLine(string.Create(
			CultureInfo.InvariantCulture,
			$"Wayfinder Benchmark ({report.SourceFiles} sources, {report.RunCount} runs, FTS={report.NodeFtsEnabled}, Valid={report.ValidationPassed})"));
		foreach (var m in report.Medians)
		{
			if (!m.NotApplicable)
			{
				Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  {m.Name}: {m.DurationMs:F2} ms"));
			}
		}
		Console.WriteLine(string.Create(
			CultureInfo.InvariantCulture,
			$"  peak_rss: {report.MedianPeakRssBytes / (1024.0 * 1024.0):F2} MiB"));
		Console.WriteLine(string.Create(
			CultureInfo.InvariantCulture,
			$"  retained_heap: {report.MedianRetainedHeapBytes / (1024.0 * 1024.0):F2} MiB"));
		Console.WriteLine(string.Create(
			CultureInfo.InvariantCulture,
			$"  database_size: {report.MedianDatabaseBytes / (1024.0 * 1024.0):F2} MiB"));
		Console.WriteLine($"  checksum: {report.OutputChecksum}");
		if (!report.ValidationPassed && !string.IsNullOrEmpty(report.ValidationError))
		{
			Console.Error.WriteLine($"Validation failed: {report.ValidationError}");
		}
	}

	private static void TryDeleteDirectory(string path)
	{
		try
		{
			if (Directory.Exists(path))
			{
				Directory.Delete(path, recursive: true);
			}
		}
		catch (IOException)
		{
		}
	}
}
