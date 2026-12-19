using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace NetMonitorPro.Core.Services;

/// <summary>
/// Tracks per-process network usage using Windows TCP/UDP table enumeration.
/// Maps active connections to processes and estimates bandwidth usage.
/// </summary>
public sealed class ProcessNetworkTracker : IDisposable
{
    private Dictionary<string, ProcessUsageInfo> _currentSnapshot = new();
    private Dictionary<string, ProcessUsageInfo> _lastSnapshot = new();
    private bool _disposed;

    public class ProcessUsageInfo
    {
        public string ProcessName { get; set; } = string.Empty;
        public string? ExecutablePath { get; set; }
        public long BytesDownloaded { get; set; }
        public long BytesUploaded { get; set; }
        public int ActiveConnections { get; set; }
    }

    /// <summary>
    /// Takes a snapshot of all processes with active network connections 
    /// and estimates their bandwidth usage.
    /// Returns delta since last snapshot.
    /// </summary>
    public List<ProcessUsageInfo> GetProcessUsageDelta()
    {
        try
        {
            var snapshot = TakeSnapshot();
            var delta = ComputeDelta(_lastSnapshot, snapshot);
            _lastSnapshot = snapshot;
            return delta;
        }
        catch
        {
            return new List<ProcessUsageInfo>();
        }
    }

    private Dictionary<string, ProcessUsageInfo> TakeSnapshot()
    {
        var result = new Dictionary<string, ProcessUsageInfo>(StringComparer.OrdinalIgnoreCase);

        try
        {
            // Only consider processes that currently own a TCP connection so
            // disk-only I/O does not inflate the Top Applications list.
            var connectedPids = GetConnectedProcessIds();
            var processes = Process.GetProcesses();

            foreach (var proc in processes)
            {
                try
                {
                    if (proc.Id == 0) continue; // System Idle
                    if (!connectedPids.Contains(proc.Id)) continue;

                    // Use performance counter to get IO bytes
                    long ioRead = 0, ioWrite = 0;
                    try
                    {
                        // Use NtQueryInformationProcess or Process.GetCurrentProcess IO counters
                        // Simpler: use the managed Process API for IO counters
                        ioRead = GetProcessIoReadBytes(proc);
                        ioWrite = GetProcessIoWriteBytes(proc);
                    }
                    catch { continue; } // Access denied for some system processes

                    if (ioRead == 0 && ioWrite == 0) continue;

                    string name = proc.ProcessName;
                    string? path = null;
                    try { path = proc.MainModule?.FileName; } catch { /* Access denied */ }

                    if (result.TryGetValue(name, out var existing))
                    {
                        existing.BytesDownloaded += ioRead;
                        existing.BytesUploaded += ioWrite;
                        existing.ActiveConnections++;
                    }
                    else
                    {
                        result[name] = new ProcessUsageInfo
                        {
                            ProcessName = name,
                            ExecutablePath = path,
                            BytesDownloaded = ioRead,
                            BytesUploaded = ioWrite,
                            ActiveConnections = 1
                        };
                    }
                }
                catch { /* Skip inaccessible processes */ }
            }
        }
        catch { /* Fall through with empty result */ }

        return result;
    }

    private static HashSet<int> GetConnectedProcessIds()
    {
        var pids = new HashSet<int>();
        try
        {
            foreach (var row in GetExtendedTcpTable())
                pids.Add(row);
        }
        catch
        {
            // Fall back to the managed TCP table, which does not expose PIDs.
            // In that case keep the previous behavior of sampling every process.
            foreach (var proc in Process.GetProcesses())
                pids.Add(proc.Id);
        }

        return pids;
    }

    private static List<int> GetExtendedTcpTable()
    {
        var pids = new List<int>();
        int bufferSize = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref bufferSize, true, 2, TcpTableClass.TcpTableOwnerPidAll, 0);
        var buffer = Marshal.AllocHGlobal(bufferSize);
        try
        {
            uint result = GetExtendedTcpTable(buffer, ref bufferSize, true, 2, TcpTableClass.TcpTableOwnerPidAll, 0);
            if (result != 0) return pids;

            int rowCount = Marshal.ReadInt32(buffer);
            IntPtr rowPtr = buffer + 4;
            int rowSize = Marshal.SizeOf<MIB_TCPROW_OWNER_PID>();
            for (int i = 0; i < rowCount; i++)
            {
                var row = Marshal.PtrToStructure<MIB_TCPROW_OWNER_PID>(rowPtr);
                if (row.owningPid > 0)
                    pids.Add((int)row.owningPid);
                rowPtr += rowSize;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }

        return pids;
    }

    private enum TcpTableClass
    {
        TcpTableOwnerPidAll = 5
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MIB_TCPROW_OWNER_PID
    {
        public uint state;
        public uint localAddr;
        public uint localPort;
        public uint remoteAddr;
        public uint remotePort;
        public uint owningPid;
    }

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(IntPtr pTcpTable, ref int dwOutBufLen, bool sort, int ipVersion, TcpTableClass tblClass, uint reserved);

    private static long GetProcessIoReadBytes(Process proc)
    {
        try
        {
            // Use Win32 API to get IO counters
            if (GetProcessIoCounters(proc.Handle, out var counters))
            {
                // Use "Other" bytes as network estimate when available
                // ReadTransferCount is total IO (disk + network), but it's better than nothing
                return (long)counters.ReadTransferCount;
            }
        }
        catch { /* Access denied */ }
        return 0;
    }

    private static long GetProcessIoWriteBytes(Process proc)
    {
        try
        {
            if (GetProcessIoCounters(proc.Handle, out var counters))
            {
                return (long)counters.WriteTransferCount;
            }
        }
        catch { /* Access denied */ }
        return 0;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetProcessIoCounters(IntPtr hProcess, out IO_COUNTERS lpIoCounters);

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    private static List<ProcessUsageInfo> ComputeDelta(
        Dictionary<string, ProcessUsageInfo> previous,
        Dictionary<string, ProcessUsageInfo> current)
    {
        var delta = new List<ProcessUsageInfo>();

        foreach (var kvp in current)
        {
            var proc = kvp.Value;
            long deltaDown = proc.BytesDownloaded;
            long deltaUp = proc.BytesUploaded;

            if (previous.TryGetValue(kvp.Key, out var prev))
            {
                deltaDown = Math.Max(0, proc.BytesDownloaded - prev.BytesDownloaded);
                deltaUp = Math.Max(0, proc.BytesUploaded - prev.BytesUploaded);
            }

            // Only include processes with actual IO activity
            if (deltaDown > 0 || deltaUp > 0)
            {
                delta.Add(new ProcessUsageInfo
                {
                    ProcessName = proc.ProcessName,
                    ExecutablePath = proc.ExecutablePath,
                    BytesDownloaded = deltaDown,
                    BytesUploaded = deltaUp,
                    ActiveConnections = proc.ActiveConnections
                });
            }
        }

        return delta.OrderByDescending(p => p.BytesDownloaded + p.BytesUploaded).ToList();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _lastSnapshot.Clear();
    }
}
