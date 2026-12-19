using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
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

        switch (Monitor.TaskbarEdge)
        {
            case TaskbarHelper.TaskbarPosition.Top:
                Left = Monitor.WorkLeft + Monitor.WorkWidth - width - 180;
                Top = Monitor.Top + pad;
                break;
            case TaskbarHelper.TaskbarPosition.Left:
                Left = Monitor.Left + pad;
                Top = Monitor.WorkTop + Monitor.WorkHeight - height - pad;
                break;
            case TaskbarHelper.TaskbarPosition.Right:
                Left = Monitor.Left + Monitor.Width - width - pad;
                Top = Monitor.WorkTop + Monitor.WorkHeight - height - pad;
                break;
            default:
                Left = Monitor.WorkLeft + Monitor.WorkWidth - width - 180;
                Top = Monitor.Top + Monitor.Height - height - pad;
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
