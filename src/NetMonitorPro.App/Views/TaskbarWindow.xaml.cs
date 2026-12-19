using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using NetMonitorPro.App.ViewModels;
using NetMonitorPro.Native.WindowsAPI;

namespace NetMonitorPro.App.Views;

public partial class TaskbarWindow : Window
{
    public MonitorHelper.MonitorInfo Monitor { get; }

    public TaskbarWindow(TaskbarViewModel viewModel, MonitorHelper.MonitorInfo monitor)
    {
        InitializeComponent();
        DataContext = viewModel;
        Monitor = monitor;
        Loaded += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            TaskbarHelper.MakeToolWindow(hwnd);
            Reposition();
        };
    }

    public void Reposition()
    {
        UpdateLayout();
        var width = ActualWidth > 0 ? ActualWidth : 180;
        var height = ActualHeight > 0 ? ActualHeight : 24;
        const double pad = 6;

        // MonitorHelper reports physical pixels; WPF Left/Top are DIPs.
        var dpi = VisualTreeHelper.GetDpi(this);
        double ToDipX(double px) => px / dpi.DpiScaleX;
        double ToDipY(double px) => px / dpi.DpiScaleY;

        var monitorLeft = ToDipX(Monitor.Left);
        var monitorTop = ToDipY(Monitor.Top);
        var monitorWidth = ToDipX(Monitor.Width);
        var monitorHeight = ToDipY(Monitor.Height);
        var workLeft = ToDipX(Monitor.WorkLeft);
        var workTop = ToDipY(Monitor.WorkTop);
        var workWidth = ToDipX(Monitor.WorkWidth);
        var workHeight = ToDipY(Monitor.WorkHeight);

        switch (Monitor.TaskbarEdge)
        {
            case TaskbarHelper.TaskbarPosition.Top:
                Left = workLeft + workWidth - width - 180;
                Top = monitorTop + pad;
                break;
            case TaskbarHelper.TaskbarPosition.Left:
                Left = monitorLeft + pad;
                Top = workTop + workHeight - height - pad;
                break;
            case TaskbarHelper.TaskbarPosition.Right:
                Left = monitorLeft + monitorWidth - width - pad;
                Top = workTop + workHeight - height - pad;
                break;
            default:
                Left = workLeft + workWidth - width - 180;
                Top = monitorTop + monitorHeight - height - pad;
                break;
        }
    }

    private void OnRightClick(object sender, MouseButtonEventArgs e)
    {
        if (Application.Current is not App app) return;

        var menu = new ContextMenu();
        var dashboard = new MenuItem { Header = "Open Dashboard" };
        dashboard.Click += (_, _) => app.OpenDashboard();
        menu.Items.Add(dashboard);

        var hide = new MenuItem { Header = "Hide Taskbar Window" };
        hide.Click += (_, _) => app.SetTaskbarWindowVisible(false);
        menu.Items.Add(hide);

        menu.IsOpen = true;
    }
}
