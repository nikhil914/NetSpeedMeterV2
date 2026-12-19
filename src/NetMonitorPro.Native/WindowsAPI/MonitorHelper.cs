using System.Runtime.InteropServices;

namespace NetMonitorPro.Native.WindowsAPI;

/// <summary>
/// Enumerates monitors and infers each display's taskbar edge from work-area insets.
/// </summary>
public static class MonitorHelper
{
    public sealed class MonitorInfo
    {
        public string DeviceName { get; init; } = string.Empty;
        public bool IsPrimary { get; init; }
        public double Left { get; init; }
        public double Top { get; init; }
        public double Width { get; init; }
        public double Height { get; init; }
        public double WorkLeft { get; init; }
        public double WorkTop { get; init; }
        public double WorkWidth { get; init; }
        public double WorkHeight { get; init; }
        public TaskbarHelper.TaskbarPosition TaskbarEdge { get; init; }
    }

    public static IReadOnlyList<MonitorInfo> GetMonitors()
    {
        var monitors = new List<MonitorInfo>();

        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (hMonitor, _, _, _) =>
        {
            var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (!GetMonitorInfo(hMonitor, ref info))
                return true;

            var bounds = info.rcMonitor;
            var work = info.rcWork;
            monitors.Add(new MonitorInfo
            {
                DeviceName = info.szDevice ?? string.Empty,
                IsPrimary = (info.dwFlags & MONITORINFOF_PRIMARY) != 0,
                Left = bounds.Left,
                Top = bounds.Top,
                Width = bounds.Right - bounds.Left,
                Height = bounds.Bottom - bounds.Top,
                WorkLeft = work.Left,
                WorkTop = work.Top,
                WorkWidth = work.Right - work.Left,
                WorkHeight = work.Bottom - work.Top,
                TaskbarEdge = InferTaskbarEdge(bounds, work)
            });
            return true;
        }, IntPtr.Zero);

        return monitors;
    }

    private static TaskbarHelper.TaskbarPosition InferTaskbarEdge(RECT bounds, RECT work)
    {
        if (work.Top > bounds.Top) return TaskbarHelper.TaskbarPosition.Top;
        if (work.Bottom < bounds.Bottom) return TaskbarHelper.TaskbarPosition.Bottom;
        if (work.Left > bounds.Left) return TaskbarHelper.TaskbarPosition.Left;
        if (work.Right < bounds.Right) return TaskbarHelper.TaskbarPosition.Right;
        return TaskbarHelper.TaskbarPosition.Bottom;
    }

    private const int MONITORINFOF_PRIMARY = 1;

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, IntPtr lprcMonitor, IntPtr dwData);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX lpmi);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public int dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }
}
