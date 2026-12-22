using System.Globalization;

namespace AgentWayfinder.Core.Benchmarking;

public static class BenchmarkLimits
{
	private readonly record struct RssAcceptance(ulong BaselineMedian, ulong Ceiling);

	private static readonly ulong[] ExactScaleRawPeakRssBytes = [453197824UL, 455016448UL, 457883648UL];

	private static readonly RssCalibration RecordedExactScaleCalibration = new(
		SourceFiles: 10000,
		Host: "Apple M2 Pro, 32 GiB, macOS 26.5.1 (25F80)",
		GoVersion: "go1.25.5 darwin/arm64",
		Commit: "a14ce063e5f9822310e20c6312125841b55fdd59",
		BinarySha256: "282c629b8eb99b02359c7280c271619558f845821dcb4fe6b9bac14be3c3cb87",
		RawPeakRssBytes: ExactScaleRawPeakRssBytes,
		BaselineMedian: 455016448UL,
		ApprovedCeiling: 477767270UL,
		NoiseAllowancePct: 5);

	private static readonly Dictionary<int, RssAcceptance> ApprovedRssBySourceFiles = new()
	{
		[10000] = new RssAcceptance(
			RecordedExactScaleCalibration.BaselineMedian,
			RecordedExactScaleCalibration.ApprovedCeiling),
	};

	private static readonly Dictionary<string, TimeSpan> DefaultApprovedLimits = new(StringComparer.Ordinal)
	{
		["initial_index"] = TimeSpan.FromSeconds(60),
		["incremental_update"] = TimeSpan.FromSeconds(2),
		["query"] = TimeSpan.FromMilliseconds(500),
		["path"] = TimeSpan.FromMilliseconds(500),
		["inspect"] = TimeSpan.FromMilliseconds(500),
	};

	private static readonly Dictionary<int, Dictionary<string, TimeSpan>> ApprovedLimitsBySourceFiles = new()
	{
		[1000] = new Dictionary<string, TimeSpan>(StringComparer.Ordinal)
		{
			["initial_index"] = TimeSpan.FromSeconds(10),
			["incremental_update"] = TimeSpan.FromSeconds(2),
			["query"] = TimeSpan.FromMilliseconds(500),
			["path"] = TimeSpan.FromMilliseconds(500),
			["inspect"] = TimeSpan.FromMilliseconds(500),
		},
		[10000] = new Dictionary<string, TimeSpan>(StringComparer.Ordinal)
		{
			["initial_index"] = TimeSpan.FromSeconds(200),
			["incremental_update"] = TimeSpan.FromSeconds(3),
		},
	};

	public static IReadOnlyList<string> MeasurementOrder { get; } =
	[
		"initial_index",
		"incremental_update",
		"query",
		"path",
		"inspect",
	];

	public static IReadOnlyList<string> PhaseMeasurementOrder { get; } =
	[
		"discovery",
		"pipeline_wall",
		"extraction",
		"extractor_busy",
		"writer_busy",
		"producer_blocked",
		"extraction_write_overlap",
		"resolution",
		"publication_preparation",
		"storage_write",
		"commit",
		"staged_transaction",
	];

	public static IReadOnlyList<string> ResolverMeasurementOrder { get; } =
	[
		"affected_source_selection",
		"contribution_restoration",
		"workspace_resolution",
		"publication_preparation",
		"storage_write",
		"commit",
	];

	public static IReadOnlyList<string> StorageWriteMeasurementOrder { get; } =
	[
		"workspace_nodes",
		"workspace_edges",
		"file_contributions",
		"contribution_nodes",
		"contribution_edges",
		"contribution_extensions",
		"contribution_dependencies",
		"contribution_exported_surfaces",
		"contribution_diagnostics",
		"contribution_unresolved_references",
		"contribution_module_bindings",
		"contribution_symbol_references",
	];

	public static RssCalibration ExactScaleRssCalibration() =>
		RecordedExactScaleCalibration with { RawPeakRssBytes = [.. ExactScaleRawPeakRssBytes] };

	public static void Validate(IReadOnlyList<BenchmarkRun> runs, int sourceFiles)
	{
		ArgumentNullException.ThrowIfNull(runs);
		if (runs.Count == 0)
		{
			throw new InvalidOperationException("benchmark requires at least one run");
		}

		var limits = GetApprovedLimitsFor(sourceFiles);
		var durations = new Dictionary<string, List<TimeSpan>>(limits.Count, StringComparer.Ordinal);

		for (var r = 0; r < runs.Count; r++)
		{
			var run = runs[r];
			var seen = new HashSet<string>(limits.Count, StringComparer.Ordinal);
			for (var i = 0; i < run.Measurements.Count; i++)
			{
				var measurement = run.Measurements[i];
				if (!limits.ContainsKey(measurement.Name))
				{
					continue;
				}
				if (!seen.Add(measurement.Name))
				{
					throw new InvalidOperationException($"benchmark run contains duplicate measurement \"{measurement.Name}\"");
				}
				if (!durations.TryGetValue(measurement.Name, out var list))
				{
					list = new List<TimeSpan>(runs.Count);
					durations[measurement.Name] = list;
				}
				list.Add(measurement.Duration);
			}

			foreach (var name in limits.Keys)
			{
				if (!seen.Contains(name))
				{
					throw new InvalidOperationException($"benchmark run is missing measurement \"{name}\"");
				}
			}
		}

		foreach (var pair in limits)
		{
			var values = durations[pair.Key];
			values.Sort();
			var median = values[values.Count / 2];
			if (median > pair.Value)
			{
				throw new InvalidOperationException(
					$"benchmark \"{pair.Key}\" median {median} exceeds approved limit {pair.Value}");
			}
		}
	}

	public static void ValidateReport(IReadOnlyList<BenchmarkRun> runs, int sourceFiles)
	{
		Validate(runs, sourceFiles);

		var checksum = string.Empty;
		for (var r = 0; r < runs.Count; r++)
		{
			var run = runs[r];
			ValidateMeasurementOrder(run.PhaseMeasurements, PhaseMeasurementOrder, "benchmark run phase measurements");
			ValidateMeasurementOrder(run.ResolverMeasurements, ResolverMeasurementOrder, "benchmark run resolver measurements");
			ValidateMeasurementOrder(run.StorageWriteMeasurements, StorageWriteMeasurementOrder, "benchmark run storage write measurements");

			for (var i = 0; i < run.StorageWriteMeasurements.Count; i++)
			{
				var measurement = run.StorageWriteMeasurements[i];
				if (!measurement.NotApplicable && measurement.Duration <= TimeSpan.Zero)
				{
					throw new InvalidOperationException(
						$"benchmark run storage write measurement \"{measurement.Name}\" has no measured duration");
				}
			}

			if (run.PeakRssBytes == 0 ||
				run.RetainedHeapBytes == 0 ||
				run.DatabaseBytes <= 0 ||
				string.IsNullOrEmpty(run.OutputChecksum))
			{
				throw new InvalidOperationException(
					"benchmark run is missing peak RSS, retained heap, database size, or output checksum");
			}

			if (run.ContributionQueueHighWater <= 0 ||
				run.ContributionQueueCapacity <= 0 ||
				run.ContributionQueueHighWater > run.ContributionQueueCapacity)
			{
				throw new InvalidOperationException(
					$"benchmark run has invalid contribution queue high-water {run.ContributionQueueHighWater} for capacity {run.ContributionQueueCapacity}");
			}

			if (string.IsNullOrEmpty(checksum))
			{
				checksum = run.OutputChecksum;
			}
			else if (!string.Equals(run.OutputChecksum, checksum, StringComparison.Ordinal))
			{
				throw new InvalidOperationException("benchmark runs have different output checksums");
			}
		}
	}

	public static void ValidateExactScaleReport(IReadOnlyList<BenchmarkRun> runs, int sourceFiles)
	{
		ArgumentNullException.ThrowIfNull(runs);
		if (runs.Count is not (3 or 5))
		{
			throw new InvalidOperationException($"exact-scale benchmark requires 3 or 5 runs, got {runs.Count}");
		}

		ValidateReport(runs, sourceFiles);

		var expectedNodes = sourceFiles * 100;
		var expectedEdges = sourceFiles * 200;
		var peakRssValues = new ulong[runs.Count];
		for (var i = 0; i < runs.Count; i++)
		{
			var run = runs[i];
			if (run.SourceFiles != sourceFiles || run.NodeCount != expectedNodes || run.EdgeCount != expectedEdges)
			{
				throw new InvalidOperationException(
					$"benchmark run contains {run.SourceFiles} source files, {run.NodeCount} nodes and {run.EdgeCount} edges, want {sourceFiles} source files, {expectedNodes} nodes and {expectedEdges} edges");
			}
			peakRssValues[i] = run.PeakRssBytes;
		}

		if (ApprovedRssBySourceFiles.TryGetValue(sourceFiles, out var acceptance))
		{
			if (acceptance.BaselineMedian == 0 ||
				acceptance.Ceiling == 0 ||
				ExactScaleRawPeakRssBytes.Length != 3)
			{
				throw new InvalidOperationException("exact-scale benchmark has no approved RSS calibration");
			}

			for (var i = 0; i < peakRssValues.Length; i++)
			{
				if (peakRssValues[i] > acceptance.Ceiling)
				{
					throw new InvalidOperationException(
						$"benchmark peak RSS {peakRssValues[i]} exceeds approved ceiling {acceptance.Ceiling}");
				}
			}
		}
	}

	public static void ValidateScaleShape(IReadOnlyList<BenchmarkRun> smaller, IReadOnlyList<BenchmarkRun> larger) =>
		_ = MeasureScaleShape(smaller, larger);

	public static ScaleShape MeasureScaleShape(IReadOnlyList<BenchmarkRun> smaller, IReadOnlyList<BenchmarkRun> larger)
	{
		ArgumentNullException.ThrowIfNull(smaller);
		ArgumentNullException.ThrowIfNull(larger);

		if (smaller.Count == 0 || larger.Count == 0)
		{
			throw new InvalidOperationException("benchmark scale shape requires smaller and larger runs");
		}

		var smallerSources = smaller[0].SourceFiles;
		var largerSources = larger[0].SourceFiles;
		if (smallerSources <= 0 || largerSources <= smallerSources)
		{
			throw new InvalidOperationException("benchmark scale shape requires increasing positive source counts");
		}

		for (var i = 0; i < smaller.Count; i++)
		{
			if (smaller[i].SourceFiles != smallerSources || smaller[i].RetainedHeapBytes == 0)
			{
				throw new InvalidOperationException("benchmark smaller scale has inconsistent source count or retained heap");
			}
		}
		for (var i = 0; i < larger.Count; i++)
		{
			if (larger[i].SourceFiles != largerSources || larger[i].RetainedHeapBytes == 0)
			{
				throw new InvalidOperationException("benchmark larger scale has inconsistent source count or retained heap");
			}
		}

		var smallerMedian = ComputeMedianUInt64(smaller, static run => run.RetainedHeapBytes);
		var largerMedian = ComputeMedianUInt64(larger, static run => run.RetainedHeapBytes);
		var sourceGrowth = (ulong)(largerSources / smallerSources);

		var shape = new ScaleShape(
			SmallerSourceFiles: smallerSources,
			LargerSourceFiles: largerSources,
			SmallerMedianRetainedHeap: smallerMedian,
			LargerMedianRetainedHeap: largerMedian,
			CorpusGrowth: (int)sourceGrowth,
			MaximumRetainedHeapGrowth: sourceGrowth / 2.0);

		if (sourceGrowth < 2 || largerMedian >= smallerMedian * sourceGrowth / 2)
		{
			throw new InvalidOperationException(
				string.Create(
					CultureInfo.InvariantCulture,
					$"benchmark retained heap median grew from {smallerMedian} to {largerMedian} while corpus growth was {sourceGrowth}x"));
		}

		return shape;
	}

	public static IReadOnlyList<BenchmarkMeasurement> Medians(IReadOnlyList<BenchmarkRun> runs) =>
		ComputeMedians(runs, MeasurementOrder, static run => run.Measurements);

	public static IReadOnlyList<BenchmarkMeasurement> PhaseMedians(IReadOnlyList<BenchmarkRun> runs) =>
		ComputeMedians(runs, PhaseMeasurementOrder, static run => run.PhaseMeasurements);

	public static IReadOnlyList<BenchmarkMeasurement> ResolverMedians(IReadOnlyList<BenchmarkRun> runs) =>
		ComputeMedians(runs, ResolverMeasurementOrder, static run => run.ResolverMeasurements);

	public static IReadOnlyList<BenchmarkMeasurement> StorageWriteMedians(IReadOnlyList<BenchmarkRun> runs) =>
		ComputeMedians(runs, StorageWriteMeasurementOrder, static run => run.StorageWriteMeasurements);

	public static IReadOnlyList<BenchmarkMeasurement> OrderStorageWriteMeasurements(
		IReadOnlyList<BenchmarkMeasurement> measurements)
	{
		ArgumentNullException.ThrowIfNull(measurements);

		var aggregates = new Dictionary<string, (TimeSpan Duration, bool Seen, bool Applicable)>(
			measurements.Count,
			StringComparer.Ordinal);

		for (var i = 0; i < measurements.Count; i++)
		{
			var measurement = measurements[i];
			aggregates.TryGetValue(measurement.Name, out var current);
			var duration = current.Duration;
			var applicable = current.Applicable;
			if (!measurement.NotApplicable)
			{
				applicable = true;
				duration += measurement.Duration;
			}
			aggregates[measurement.Name] = (duration, Seen: true, applicable);
		}

		var ordered = new BenchmarkMeasurement[StorageWriteMeasurementOrder.Count];
		for (var i = 0; i < StorageWriteMeasurementOrder.Count; i++)
		{
			var name = StorageWriteMeasurementOrder[i];
			if (!aggregates.TryGetValue(name, out var value) || !value.Seen)
			{
				throw new InvalidOperationException($"missing required storage write measurement \"{name}\"");
			}
			ordered[i] = new BenchmarkMeasurement(name, value.Duration, NotApplicable: !value.Applicable);
		}
		return ordered;
	}

	private static Dictionary<string, TimeSpan> GetApprovedLimitsFor(int sourceFiles) =>
		ApprovedLimitsBySourceFiles.TryGetValue(sourceFiles, out var limits)
			? limits
			: DefaultApprovedLimits;

	private static void ValidateMeasurementOrder(
		IReadOnlyList<BenchmarkMeasurement> measurements,
		IReadOnlyList<string> order,
		string context)
	{
		if (measurements.Count != order.Count)
		{
			throw new InvalidOperationException($"{context}: got {measurements.Count}, want {order.Count}");
		}

		for (var i = 0; i < order.Count; i++)
		{
			if (!string.Equals(measurements[i].Name, order[i], StringComparison.Ordinal))
			{
				throw new InvalidOperationException(
					$"{context}: measurement {i} is \"{measurements[i].Name}\", want \"{order[i]}\"");
			}
		}
	}

	private static ulong ComputeMedianUInt64(IReadOnlyList<BenchmarkRun> runs, Func<BenchmarkRun, ulong> selector)
	{
		var values = new ulong[runs.Count];
		for (var i = 0; i < runs.Count; i++)
		{
			values[i] = selector(runs[i]);
		}
		Array.Sort(values);
		return values[values.Length / 2];
	}

	private static BenchmarkMeasurement[] ComputeMedians(
		IReadOnlyList<BenchmarkRun> runs,
		IReadOnlyList<string> order,
		Func<BenchmarkRun, IReadOnlyList<BenchmarkMeasurement>> selector)
	{
		ArgumentNullException.ThrowIfNull(runs);

		var durations = new Dictionary<string, List<TimeSpan>>(order.Count, StringComparer.Ordinal);
		var applicable = new HashSet<string>(order.Count, StringComparer.Ordinal);

		for (var r = 0; r < runs.Count; r++)
		{
			var list = selector(runs[r]);
			for (var i = 0; i < list.Count; i++)
			{
				var measurement = list[i];
				if (measurement.NotApplicable)
				{
					continue;
				}
				applicable.Add(measurement.Name);
				if (!durations.TryGetValue(measurement.Name, out var values))
				{
					values = new List<TimeSpan>(runs.Count);
					durations[measurement.Name] = values;
				}
				values.Add(measurement.Duration);
			}
		}

		var result = new BenchmarkMeasurement[order.Count];
		for (var i = 0; i < order.Count; i++)
		{
			var name = order[i];
			if (!applicable.Contains(name))
			{
				result[i] = new BenchmarkMeasurement(name, TimeSpan.Zero, NotApplicable: true);
				continue;
			}

			var values = durations[name];
			values.Sort();
			result[i] = new BenchmarkMeasurement(name, values[values.Count / 2]);
		}
		return result;
	}
}
