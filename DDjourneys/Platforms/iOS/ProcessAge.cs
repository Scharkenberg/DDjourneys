using System.Runtime.InteropServices;

namespace DDjourneys.Platforms.iOS;

/// <summary>How long the process has been running: .NET does not say it on iOS (Process.StartTime).</summary>
internal static partial class ProcessAge
{
	/// <summary>0 when the system does not say. iOS may start an app ahead of its opening: the time is very long then.</summary>
	public static unsafe double Milliseconds()
	{
		// CTL_KERN, KERN_PROC, KERN_PROC_PID; kinfo_proc (648 bytes) begins with the start time as a timeval.
		int* name = stackalloc int[] { 1, 14, 1, Environment.ProcessId };
		byte* info = stackalloc byte[1024];
		nuint size = 1024;

		if (SysCtl(name, 4, info, &size, null, 0) != 0 || size < 16) return 0;

		DateTimeOffset began = DateTimeOffset.FromUnixTimeSeconds(*(long*)info).AddMicroseconds(*(int*)(info + 8));

		return (DateTimeOffset.UtcNow - began).TotalMilliseconds;
	}

	[LibraryImport("libc", EntryPoint = "sysctl")]
	private static unsafe partial int SysCtl(int* name, uint count, void* old, nuint* oldSize, void* value, nuint valueSize);
}
