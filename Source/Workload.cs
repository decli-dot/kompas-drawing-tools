using System;
using System.Runtime.InteropServices;

namespace KompasDrawingTools;

internal static class Workload
{
    internal const long MiB = 1024L * 1024;
    // Cap shared managed geometry, not the working set. No preallocation.
    internal static long Budget(long physical, long available) =>
        Math.Max(64 * MiB, Math.Min(4096 * MiB, Math.Min(physical / 8, available / 4)));

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        internal uint Length, Load;
        internal long Physical, Available, PageFile, FreePageFile, Virtual, FreeVirtual, Extended;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    internal static long MemoryBudget()
    {
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref status) ? Budget(status.Physical, status.Available) : 64 * MiB;
    }

    // Leave room for KOMPAS and the UI on small machines.
    internal static int Workers => Math.Min(8, Math.Max(1, Environment.ProcessorCount / 2));
}
