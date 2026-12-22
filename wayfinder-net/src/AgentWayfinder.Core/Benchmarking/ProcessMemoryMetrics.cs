using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace AgentWayfinder.Core.Benchmarking;

public static partial class ProcessMemoryMetrics
{
	private const int RusageSelf = 0;

	public static ulong GetPeakRssBytes()
	{
		if (OperatingSystem.IsMacOS())
		{
			if (GetRusageMacOS(RusageSelf, out var usage) == 0 && usage.RuMaxRss > 0)
			{
				return (ulong)usage.RuMaxRss;
			}
			return 0;
		}

		if (OperatingSystem.IsLinux())
		{
			if (GetRusageLinux(RusageSelf, out var usage) == 0 && usage.RuMaxRss > 0)
			{
				return (ulong)usage.RuMaxRss * 1024UL;
			}
			return 0;
		}

		if (OperatingSystem.IsWindows())
		{
			var counters = new ProcessMemoryCounters
			{
				Cb = (uint)Unsafe.SizeOf<ProcessMemoryCounters>(),
			};
			if (K32GetProcessMemoryInfo(GetCurrentProcess(), ref counters, counters.Cb))
			{
				return counters.PeakWorkingSetSize;
			}
			return 0;
		}

		return 0;
	}

	public static ulong GetRetainedHeapBytes()
	{
		GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
		GC.WaitForPendingFinalizers();
		GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
		return (ulong)GC.GetTotalMemory(forceFullCollection: false);
	}

	[LibraryImport("libSystem.B.dylib", EntryPoint = "getrusage", SetLastError = true)]
	private static partial int GetRusageMacOS(int who, out UnixRusage usage);

	[LibraryImport("libc", EntryPoint = "getrusage", SetLastError = true)]
	private static partial int GetRusageLinux(int who, out UnixRusage usage);

	[LibraryImport("kernel32.dll", EntryPoint = "GetCurrentProcess")]
	[DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
	private static partial nint GetCurrentProcess();

	[LibraryImport("kernel32.dll", EntryPoint = "K32GetProcessMemoryInfo", SetLastError = true)]
	[DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static partial bool K32GetProcessMemoryInfo(
		nint process,
		ref ProcessMemoryCounters counters,
		uint size);

	[StructLayout(LayoutKind.Sequential)]
	private struct UnixRusage
	{
		public nint UtSec;
		public nint UtUsec;
		public nint StSec;
		public nint StUsec;
		public nint RuMaxRss;
		public nint RuIxRss;
		public nint RuIdRss;
		public nint RuIsRss;
		public nint RuMinFlt;
		public nint RuMajFlt;
		public nint RuNSwap;
		public nint RuInBlock;
		public nint RuOuBlock;
		public nint RuMsgSnd;
		public nint RuMsgRcv;
		public nint RuNSignals;
		public nint RuNVcsw;
		public nint RuNIvcsw;
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct ProcessMemoryCounters
	{
		public uint Cb;
		public uint PageFaultCount;
		public nuint PeakWorkingSetSize;
		public nuint WorkingSetSize;
		public nuint QuotaPeakPagedPoolUsage;
		public nuint QuotaPagedPoolUsage;
		public nuint QuotaPeakNonPagedPoolUsage;
		public nuint QuotaNonPagedPoolUsage;
		public nuint PagefileUsage;
		public nuint PeakPagefileUsage;
	}
}
