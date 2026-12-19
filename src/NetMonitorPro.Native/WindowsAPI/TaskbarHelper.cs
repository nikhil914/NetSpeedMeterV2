using System.Runtime.InteropServices;

namespace NetMonitorPro.Native.WindowsAPI;

/// <summary>
/// Detects taskbar position and screen work area for overlay snapping.
/// </summary>
public static class TaskbarHelper
{
    public enum TaskbarPosition
    {
        Bottom, Top, Left, Right, Unknown
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct APPBARDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public RECT rc;
        public int lParam;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("shell32.dll")]
    private static extern IntPtr SHAppBarMessage(uint dwMessage, ref APPBARDATA pData);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
        int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_LAYERED = 0x00080000;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    private const uint ABM_GETTASKBARPOS = 5;
    private const uint ABE_LEFT = 0;
    private const uint ABE_TOP = 1;
    private const uint ABE_RIGHT = 2;
    private const uint ABE_BOTTOM = 3;

    /// <summary>
    /// Gets the current taskbar position using the Shell API.
    /// </summary>
    public static TaskbarPosition GetTaskbarPosition()
    {
        var data = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>() };
        SHAppBarMessage(ABM_GETTASKBARPOS, ref data);

        return data.uEdge switch
        {
            ABE_LEFT => TaskbarPosition.Left,
            ABE_TOP => TaskbarPosition.Top,
            ABE_RIGHT => TaskbarPosition.Right,
            ABE_BOTTOM => TaskbarPosition.Bottom,
            _ => TaskbarPosition.Bottom
        };
    }

    /// <summary>
    /// Calculates the overlay snap position near the taskbar.
    /// </summary>
    /// <param name="overlayWidth">Overlay window width.</param>
    /// <param name="overlayHeight">Overlay window height.</param>
    /// <param name="workArea">System work area (from SystemParameters).</param>
    /// <param name="screenWidth">Primary screen width.</param>
    /// <param name="screenHeight">Primary screen height.</param>
    public static (double Left, double Top) GetOverlaySnapPosition(
        double overlayWidth, double overlayHeight,
        (double Left, double Top, double Width, double Height) workArea,
        double screenWidth, double screenHeight)
    {
        const double offset = 5;
        var position = GetTaskbarPosition();

        return position switch
        {
            TaskbarPosition.Bottom => (
                workArea.Left + workArea.Width - overlayWidth - offset,
                workArea.Top + workArea.Height - overlayHeight - offset),

            TaskbarPosition.Top => (
                workArea.Left + workArea.Width - overlayWidth - offset,
                workArea.Top + offset),

            TaskbarPosition.Right => (
                workArea.Left + workArea.Width - overlayWidth - offset,
                workArea.Top + workArea.Height - overlayHeight - offset),

            TaskbarPosition.Left => (
                workArea.Left + offset,
                workArea.Top + workArea.Height - overlayHeight - offset),

            _ => (screenWidth - overlayWidth - offset - 50,
                  screenHeight - overlayHeight - offset - 50)
        };
    }

    /// <summary>
    /// Forces a window to stay on top of all other windows using Win32 API.
    /// </summary>
    public static void ForceTopmost(IntPtr hwnd)
    {
        SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    /// <summary>
    /// Enables or disables mouse click-through on a layered window.
    /// </summary>
    public static void SetClickThrough(IntPtr hwnd, bool enabled)
    {
        if (hwnd == IntPtr.Zero) return;

        int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
        if (enabled)
            exStyle |= WS_EX_LAYERED | WS_EX_TRANSPARENT;
        else
            exStyle &= ~WS_EX_TRANSPARENT;

        SetWindowLong(hwnd, GWL_EXSTYLE, exStyle);
    }

    /// <summary>
    /// Marks a window as a tool window so it stays off the taskbar and Alt-Tab list.
    /// </summary>
    public static void MakeToolWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
        SetWindowLong(hwnd, GWL_EXSTYLE, exStyle | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
    }
}
