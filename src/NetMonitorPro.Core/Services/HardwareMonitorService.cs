using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace NetMonitorPro.Core.Services;

/// <summary>
/// Samples CPU and memory usage for the overlay and taskbar windows.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class HardwareMonitorService : IDisposable
{
    private readonly PerformanceCounter? _cpuCounter;
    private bool _disposed;

    public HardwareMonitorService()
    {
        try
        {
            _cpuCounter = new PerformanceCounter("Processor", "% Processor Time", "_Total");
            _ = _cpuCounter.NextValue();
        }
        catch
        {
            _cpuCounter = null;
        }
    }

    public (float CpuPercent, float RamPercent) Sample()
    {
        float cpu = 0;
        try { cpu = _cpuCounter?.NextValue() ?? 0; }
        catch { cpu = 0; }

        float ram = 0;
        try
        {
            var status = new MEMORYSTATUSEX();
            if (GlobalMemoryStatusEx(status) && status.ullTotalPhys > 0)
            {
                ram = (float)((status.ullTotalPhys - status.ullAvailPhys) * 100.0 / status.ullTotalPhys);
            }
        }
        catch { ram = 0; }

        return (Math.Clamp(cpu, 0, 100), Math.Clamp(ram, 0, 100));
    }

    [StructLayout(LayoutKind.Sequential)]
    private sealed class MEMORYSTATUSEX
    {
        public uint dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>();
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX lpBuffer);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cpuCounter?.Dispose();
    }
}
