using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Microsoft.Extensions.DependencyInjection;
using NetMonitorPro.App.ViewModels;
using NetMonitorPro.App.Views;
using NetMonitorPro.Core.Interfaces;
using NetMonitorPro.Core.Models;
using NetMonitorPro.Core.Services;
using NetMonitorPro.App.Services;
using NetMonitorPro.Data.Repositories;
using NetMonitorPro.Native.WindowsAPI;
using H.NotifyIcon;

namespace NetMonitorPro.App;

/// <summary>
/// Application entry point. Sets up dependency injection and launches the overlay.
/// </summary>
public partial class App : Application
{
    private ServiceProvider? _serviceProvider;
    private TaskbarIcon? _trayIcon;
    private OverlayWindow? _overlayWindow;
    private DashboardWindow? _dashboardWindow;
    private System.Windows.Controls.MenuItem? _showHideMenuItem;
    private System.Windows.Controls.MenuItem? _taskbarMenuItem;
    private System.Windows.Controls.MenuItem? _adapterMenuItem;
    private readonly List<TaskbarWindow> _taskbarWindows = new();

    // Usage history tracking
    private DispatcherTimer? _usageFlushTimer;
    private DispatcherTimer? _hardwareTimer;
    private long _accumulatedDown;
    private long _accumulatedUp;
    private long _peakDown;
    private long _peakUp;
    private readonly object _usageLock = new();

    // Session tracking
    private int _currentSessionId;
    private long _sessionTotalDown;
    private long _sessionTotalUp;
    private int _sessionTickCount;

    public static ServiceProvider? Services { get; private set; }

    public const string SingleInstanceMutexName = "NetMonitorPro.SingleInstance";
    public const string ShowInstanceEventName = "NetMonitorPro.ShowInstance";

    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _showInstanceEvent;
    private CancellationTokenSource? _showInstanceCts;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (!TryClaimSingleInstance())
        {
            Shutdown();
            return;
        }

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnAppDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;

        // Build DI container
        var services = new ServiceCollection();
        ConfigureServices(services);
        _serviceProvider = services.BuildServiceProvider();
        Services = _serviceProvider;

        // Load settings
        var settingsService = _serviceProvider.GetRequiredService<ISettingsService>();
        settingsService.Load();

        // Initialize database (await to ensure tables exist before any writes)
        var db = _serviceProvider.GetRequiredService<DatabaseService>();
        try
        {
            await db.InitializeAsync();
        }
        catch { /* DB init failed — usage tracking will be unavailable */ }

        // Apply saved theme
        var themeService = _serviceProvider.GetRequiredService<ThemeService>();
        ApplyConfiguredTheme();

        // Start network monitoring
        var monitor = _serviceProvider.GetRequiredService<INetworkMonitorService>();
        monitor.StartMonitoring();

        // Subscribe to stats for usage history tracking
        monitor.StatsUpdated += OnStatsUpdatedForUsage;

        // Start a monitoring session
        try
        {
            var adapterName = monitor.LatestStats?.AdapterName ?? "Unknown";
            _currentSessionId = await db.StartSessionAsync(adapterName);
            await db.LogEventAsync("APP_START", "NetMonitor Pro started", "INFO");
        }
        catch { /* Session start failed — non-critical */ }

        // Start alert service (eagerly to begin monitoring)
        var alerts = _serviceProvider.GetRequiredService<AlertService>();
        try
        {
            var today = DateTime.Today.ToString("yyyy-MM-dd");
            var (dayDown, dayUp, _, _) = await db.GetDaySummaryAsync(today);
            alerts.SeedTodayUsage(dayDown, dayUp);
        }
        catch { /* Seed is best-effort */ }
        alerts.AlertTriggered += OnAlertTriggered;

        // Take initial process snapshot (so first delta will be meaningful)
        try
        {
            var tracker = _serviceProvider.GetRequiredService<ProcessNetworkTracker>();
            tracker.GetProcessUsageDelta(); // seed the baseline
        }
        catch { /* Process tracking init failed — non-critical */ }

        // Show overlay window unless the user asked to start minimized
        _overlayWindow = _serviceProvider.GetRequiredService<OverlayWindow>();
        SetWindowIcon(_overlayWindow);
        if (!settingsService.Settings.StartMinimized)
            _overlayWindow.Show();

        // Setup system tray icon
        SetupTrayIcon();
        if (settingsService.Settings.StartMinimized && _showHideMenuItem != null)
            _showHideMenuItem.IsChecked = false;

        settingsService.SettingsSaved += (_, _) => Dispatcher.Invoke(ApplyLiveSettings);
        monitor.AdaptersChanged += (_, _) => Dispatcher.Invoke(RebuildAdapterMenus);
        ApplyLiveSettings();
        StartShowInstanceListener();
        _ = CheckForUpdatesAsync(silentIfCurrent: true);

        // Start usage flush timer (every 30 seconds for better granularity)
        _usageFlushTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(30)
        };
        _usageFlushTimer.Tick += OnUsageFlushTick;
        _usageFlushTimer.Start();

        _hardwareTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _hardwareTimer.Tick += OnHardwareTick;
        _hardwareTimer.Start();
        OnHardwareTick(null, EventArgs.Empty);
    }

    private void OnStatsUpdatedForUsage(object? sender, NetworkStats stats)
    {
        lock (_usageLock)
        {
            _accumulatedDown += Math.Max(0, stats.DownloadBytesDelta);
            _accumulatedUp += Math.Max(0, stats.UploadBytesDelta);
            _peakDown = Math.Max(_peakDown, stats.DownloadBytesPerSecond);
            _peakUp = Math.Max(_peakUp, stats.UploadBytesPerSecond);

            // Track session totals
            _sessionTotalDown += Math.Max(0, stats.DownloadBytesDelta);
            _sessionTotalUp += Math.Max(0, stats.UploadBytesDelta);
            _sessionTickCount++;
        }
    }

    private async void OnUsageFlushTick(object? sender, EventArgs e)
    {
        long down, up, peakD, peakU;
        lock (_usageLock)
        {
            down = _accumulatedDown;
            up = _accumulatedUp;
            peakD = _peakDown;
            peakU = _peakUp;
            _accumulatedDown = 0;
            _accumulatedUp = 0;
            _peakDown = 0;
            _peakUp = 0;
        }

        if (down == 0 && up == 0) return;

        try
        {
            var db = _serviceProvider?.GetService<DatabaseService>();
            var monitor = _serviceProvider?.GetService<INetworkMonitorService>();
            if (db == null) return;

            var adapterName = monitor?.LatestStats?.AdapterName ?? "Unknown";
            var now = DateTime.Now;
            var today = now.ToString("yyyy-MM-dd");
            var hour = now.Hour;

            // Write to both daily and hourly tables
            await db.UpsertDailyUsageAsync(today, adapterName, down, up, peakD, peakU);
            await db.UpsertHourlyUsageAsync(today, hour, adapterName, down, up, peakD, peakU);
        }
        catch
        {
            // DB write failed — skip this flush
        }

        // Track per-process usage
        try
        {
            var tracker = _serviceProvider?.GetService<ProcessNetworkTracker>();
            var db = _serviceProvider?.GetService<DatabaseService>();
            if (tracker == null || db == null) return;

            var delta = tracker.GetProcessUsageDelta();
            var today = DateTime.Today.ToString("yyyy-MM-dd");

            foreach (var proc in delta)
            {
                if (proc.BytesDownloaded > 1024 || proc.BytesUploaded > 1024)  // Only track if > 1KB
                {
                    await db.UpsertProcessUsageAsync(
                        today, proc.ProcessName, proc.ExecutablePath,
                        proc.BytesDownloaded, proc.BytesUploaded);
                }
            }
        }
        catch
        {
            // Process tracking failed — non-critical
        }
    }

    private static void ConfigureServices(IServiceCollection services)
    {
        // Core services (singleton — shared state)
        services.AddSingleton<ISettingsService, SettingsService>();
        services.AddSingleton<INetworkMonitorService, NetworkMonitorService>();
        services.AddSingleton<DatabaseService>();
        services.AddSingleton<SpeedTestService>();
        services.AddSingleton<AlertService>();
        services.AddSingleton<ProcessNetworkTracker>();
        services.AddSingleton<HardwareMonitorService>();
        services.AddSingleton<UpdateService>();
        services.AddSingleton<ThemeService>();

        // ViewModels (transient — one per window)
        services.AddTransient<OverlayViewModel>();
        services.AddTransient<DashboardViewModel>();
        services.AddSingleton<TaskbarViewModel>();

        // Views
        services.AddTransient<OverlayWindow>();
        services.AddTransient<DashboardWindow>();
    }

    private void SetupTrayIcon()
    {
        _trayIcon = new TaskbarIcon
        {
            ToolTipText = "NetMonitor Pro — Click to show/hide",
            ContextMenu = CreateTrayContextMenu(),
        };

        // Load tray icon from embedded PNG resource
        try
        {
            var resourceInfo = GetResourceStream(new Uri("pack://application:,,,/Assets/Nsm tray logo.png"));
            if (resourceInfo != null)
            {
                using var pngStream = resourceInfo.Stream;
                using var bitmap = new System.Drawing.Bitmap(pngStream);
                using var resized = new System.Drawing.Bitmap(bitmap, new System.Drawing.Size(32, 32));
                var hIcon = resized.GetHicon();
                _trayIcon.Icon = System.Drawing.Icon.FromHandle(hIcon);
            }
        }
        catch
        {
            // Fallback: use a generated text icon so tray is always visible
        }

        // If custom icon failed, use generated icon
        if (_trayIcon.Icon == null)
        {
            _trayIcon.IconSource = new GeneratedIconSource
            {
                Text = "N",
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#00E676")),
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#1A1A2E")),
                FontSize = 18,
                FontWeight = FontWeights.Bold,
            };
        }

        _trayIcon.ForceCreate(false);
        _trayIcon.TrayMouseDoubleClick += (_, _) => ToggleOverlayVisibility();
    }

    private System.Windows.Controls.ContextMenu CreateTrayContextMenu()
    {
        var menu = new System.Windows.Controls.ContextMenu();

        _showHideMenuItem = new System.Windows.Controls.MenuItem
        {
            Header = "👁  Show / Hide Overlay",
            IsCheckable = true,
            IsChecked = true // Overlay starts visible
        };
        _showHideMenuItem.Click += (_, _) => ToggleOverlayVisibility();
        menu.Items.Add(_showHideMenuItem);

        _taskbarMenuItem = new System.Windows.Controls.MenuItem
        {
            Header = "📌  Show Taskbar Window",
            IsCheckable = true,
            IsChecked = _serviceProvider?.GetService<ISettingsService>()?.Settings.ShowTaskbarWindow ?? false
        };
        _taskbarMenuItem.Click += (_, _) => SetTaskbarWindowVisible(_taskbarMenuItem.IsChecked);
        menu.Items.Add(_taskbarMenuItem);

        _adapterMenuItem = new System.Windows.Controls.MenuItem { Header = "📡  Select Connection" };
        menu.Items.Add(_adapterMenuItem);
        RebuildAdapterMenus();

        var dashboard = new System.Windows.Controls.MenuItem { Header = "📊  Open Dashboard" };
        dashboard.Click += (_, _) => OpenDashboard();
        menu.Items.Add(dashboard);

        var updates = new System.Windows.Controls.MenuItem { Header = "⬆  Check for Updates" };
        updates.Click += async (_, _) => await CheckForUpdatesAsync(silentIfCurrent: false);
        menu.Items.Add(updates);

        menu.Items.Add(new System.Windows.Controls.Separator());

        var quit = new System.Windows.Controls.MenuItem { Header = "❌  Quit" };
        quit.Click += (_, _) => _ = ShutdownApp();
        menu.Items.Add(quit);

        return menu;
    }

    public void ApplySelectedAdapter()
    {
        _serviceProvider?.GetService<INetworkMonitorService>()?.ApplySettings();
        RebuildAdapterMenus();
    }

    public void RefreshConnections()
    {
        _serviceProvider?.GetService<INetworkMonitorService>()?.RefreshAdapters();
        RebuildAdapterMenus();
    }

    public void SetTaskbarWindowVisible(bool visible)
    {
        var settings = _serviceProvider?.GetService<ISettingsService>();
        if (settings == null) return;

        settings.Settings.ShowTaskbarWindow = visible;
        settings.Save();
        if (_taskbarMenuItem != null)
            _taskbarMenuItem.IsChecked = visible;
        RefreshTaskbarWindows();
    }

    private void ApplyLiveSettings()
    {
        var settings = _serviceProvider?.GetService<ISettingsService>();
        if (settings == null) return;

        if (_taskbarMenuItem != null)
            _taskbarMenuItem.IsChecked = settings.Settings.ShowTaskbarWindow;

        ApplyConfiguredTheme();
        RefreshTaskbarWindows();
        RebuildAdapterMenus();
    }

    private void ApplyConfiguredTheme()
    {
        var settings = _serviceProvider?.GetService<ISettingsService>();
        var themeService = _serviceProvider?.GetService<ThemeService>();
        if (settings == null || themeService == null) return;

        if (settings.Settings.AutoAdaptTheme)
        {
            themeService.ApplyTheme(IsWindowsLightTheme() ? "Light" : "Dark");
            return;
        }

        themeService.ApplyTheme(settings.Settings.SelectedTheme);
    }

    private static bool IsWindowsLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            var value = key?.GetValue("AppsUseLightTheme");
            return value is int i && i > 0;
        }
        catch
        {
            return false;
        }
    }

    private void OnHardwareTick(object? sender, EventArgs e)
    {
        var settings = _serviceProvider?.GetService<ISettingsService>();
        if (settings?.Settings.ShowHardwareMetrics != true) return;

        try
        {
            var hardware = _serviceProvider?.GetService<HardwareMonitorService>();
            if (hardware == null) return;
            var (cpu, ram) = hardware.Sample();
            _serviceProvider?.GetService<TaskbarViewModel>()?.UpdateHardware(cpu, ram);

            if (_overlayWindow?.DataContext is OverlayViewModel overlayVm)
                overlayVm.UpdateHardware(cpu, ram);
        }
        catch { /* Hardware sampling is optional */ }
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category != UserPreferenceCategory.General) return;
        Dispatcher.Invoke(ApplyConfiguredTheme);
    }

    private void RefreshTaskbarWindows()
    {
        foreach (var window in _taskbarWindows)
        {
            window.Close();
        }
        _taskbarWindows.Clear();

        var settings = _serviceProvider?.GetService<ISettingsService>();
        var vm = _serviceProvider?.GetService<TaskbarViewModel>();
        if (settings == null || vm == null || !settings.Settings.ShowTaskbarWindow)
            return;

        foreach (var monitor in MonitorHelper.GetMonitors())
        {
            if (!monitor.IsPrimary && !settings.Settings.ShowTaskbarOnSecondary)
                continue;

            var window = new TaskbarWindow(vm, monitor);
            _taskbarWindows.Add(window);
            window.Show();
        }
    }

    private void RebuildAdapterMenus()
    {
        if (_adapterMenuItem == null) return;

        _adapterMenuItem.Items.Clear();
        var settings = _serviceProvider?.GetService<ISettingsService>();
        var monitor = _serviceProvider?.GetService<INetworkMonitorService>();
        if (settings == null || monitor == null) return;

        var auto = new System.Windows.Controls.MenuItem
        {
            Header = "Auto select",
            IsCheckable = true,
            IsChecked = string.IsNullOrEmpty(settings.Settings.SelectedAdapterName)
        };
        auto.Click += (_, _) =>
        {
            settings.Settings.SelectedAdapterName = null;
            settings.Save();
            ApplySelectedAdapter();
        };
        _adapterMenuItem.Items.Add(auto);

        var refresh = new System.Windows.Controls.MenuItem { Header = "Refresh connection list" };
        refresh.Click += (_, _) => RefreshConnections();
        _adapterMenuItem.Items.Add(refresh);
        _adapterMenuItem.Items.Add(new System.Windows.Controls.Separator());

        foreach (var adapter in monitor.GetAdapters())
        {
            var item = new System.Windows.Controls.MenuItem
            {
                Header = $"{adapter.Name} ({adapter.Status})",
                IsCheckable = true,
                IsChecked = adapter.Name == settings.Settings.SelectedAdapterName
            };
            var name = adapter.Name;
            item.Click += (_, _) =>
            {
                settings.Settings.SelectedAdapterName = name;
                settings.Save();
                ApplySelectedAdapter();
            };
            _adapterMenuItem.Items.Add(item);
        }
    }

    public void OpenDashboard()
    {
        if (_dashboardWindow is { IsLoaded: true })
        {
            _dashboardWindow.Activate();
            return;
        }

        _dashboardWindow = _serviceProvider!.GetRequiredService<DashboardWindow>();
        SetWindowIcon(_dashboardWindow);
        _dashboardWindow.Show();
    }

    private static void SetWindowIcon(Window window)
    {
        try
        {
            // Try ICO first (best quality for window title bar and taskbar)
            window.Icon = new BitmapImage(new Uri("pack://application:,,,/Assets/NetMonitorPro.ico"));
        }
        catch
        {
            try
            {
                // Fallback to PNG
                window.Icon = new BitmapImage(new Uri("pack://application:,,,/Assets/Nsm Pro App Logo.png"));
            }
            catch
            {
                // No icon available — window will use default
            }
        }
    }

    private void ToggleOverlayVisibility()
    {
        if (_overlayWindow == null) return;

        if (_overlayWindow.IsVisible)
            _overlayWindow.Hide();
        else
            _overlayWindow.Show();

        // Update tray checkmark to reflect current visibility
        if (_showHideMenuItem != null)
            _showHideMenuItem.IsChecked = _overlayWindow.IsVisible;
    }

    private async Task ShutdownApp()
    {
        // Stop usage timer
        _usageFlushTimer?.Stop();

        // Unsubscribe from stats
        var monitor = _serviceProvider?.GetService<INetworkMonitorService>();
        if (monitor != null)
            monitor.StatsUpdated -= OnStatsUpdatedForUsage;

        var settings = _serviceProvider?.GetService<ISettingsService>();
        settings?.Save();

        // End session with accumulated stats
        try
        {
            var db = _serviceProvider?.GetService<DatabaseService>();
            if (db != null && _currentSessionId > 0)
            {
                var avgDown = _sessionTickCount > 0 ? _sessionTotalDown / _sessionTickCount : 0;
                var avgUp = _sessionTickCount > 0 ? _sessionTotalUp / _sessionTickCount : 0;
                await db.EndSessionAsync(_currentSessionId, _sessionTotalDown, _sessionTotalUp, avgDown, avgUp);
                await db.LogEventAsync("APP_STOP", "NetMonitor Pro stopped", "INFO");
            }
        }
        catch { /* Non-critical */ }

        monitor?.Dispose();

        var tracker = _serviceProvider?.GetService<ProcessNetworkTracker>();
        tracker?.Dispose();

        _serviceProvider?.GetService<HardwareMonitorService>()?.Dispose();
        _serviceProvider?.GetService<TaskbarViewModel>()?.Dispose();

        var dbDispose = _serviceProvider?.GetService<DatabaseService>();
        dbDispose?.Dispose();

        foreach (var window in _taskbarWindows)
            window.Close();
        _taskbarWindows.Clear();

        _trayIcon?.Dispose();
        _serviceProvider?.Dispose();

        Shutdown();
    }

    private bool TryClaimSingleInstance()
    {
        _singleInstanceMutex = new Mutex(true, SingleInstanceMutexName, out bool createdNew);
        if (createdNew)
            return true;

        try
        {
            using var showEvent = EventWaitHandle.OpenExisting(ShowInstanceEventName);
            showEvent.Set();
        }
        catch
        {
            // Existing instance may still be starting.
        }

        return false;
    }

    private void StartShowInstanceListener()
    {
        _showInstanceEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowInstanceEventName);
        _showInstanceCts = new CancellationTokenSource();
        var token = _showInstanceCts.Token;

        _ = Task.Run(() =>
        {
            while (!token.IsCancellationRequested)
            {
                if (_showInstanceEvent.WaitOne(500))
                    Dispatcher.Invoke(BringExistingInstanceForward);
            }
        }, token);
    }

    private void BringExistingInstanceForward()
    {
        if (_overlayWindow != null)
        {
            _overlayWindow.Show();
            _overlayWindow.Activate();
        }

        OpenDashboard();
    }

    public async Task CheckForUpdatesAsync(bool silentIfCurrent)
    {
        var updates = _serviceProvider?.GetService<UpdateService>();
        if (updates == null) return;

        try
        {
            var current = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 3, 1);
            var result = await updates.CheckAsync(current);
            if (!result.IsUpdateAvailable)
            {
                if (!silentIfCurrent)
                {
                    MessageBox.Show(
                        $"You are running the latest version ({current.ToString(3)}).",
                        "NetMonitor Pro Update",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }
                return;
            }

            var answer = MessageBox.Show(
                $"NetMonitor Pro {result.LatestVersion.ToString(3)} is available.\n\nInstall it now? The installer will replace this version and keep your settings.",
                "NetMonitor Pro Update",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (answer != MessageBoxResult.Yes)
                return;

            var installerPath = await updates.DownloadInstallerAsync(result);
            Process.Start(new ProcessStartInfo
            {
                FileName = installerPath,
                Arguments = "/SILENT /CLOSEAPPLICATIONS /NORESTART",
                UseShellExecute = true
            });
            await ShutdownApp();
        }
        catch (Exception ex)
        {
            if (!silentIfCurrent)
            {
                MessageBox.Show(
                    $"Could not check for updates:\n{ex.Message}",
                    "NetMonitor Pro Update",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _showInstanceCts?.Cancel();
        _showInstanceEvent?.Dispose();
        try { _singleInstanceMutex?.ReleaseMutex(); } catch { /* not owned */ }
        _singleInstanceMutex?.Dispose();
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        _hardwareTimer?.Stop();
        _usageFlushTimer?.Stop();
        _trayIcon?.Dispose();
        _serviceProvider?.Dispose();
        base.OnExit(e);
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.Resume) return;

        try
        {
            _serviceProvider?.GetService<INetworkMonitorService>()?.ResetCounters();
        }
        catch { /* Resume reseed is best-effort */ }
    }

    private async void OnAlertTriggered(string type, string message)
    {
        try
        {
            var db = _serviceProvider?.GetService<DatabaseService>();
            if (db != null)
            {
                var severity = type == "Disconnect" ? "CRITICAL" : "WARNING";
                await db.LogEventAsync(type.ToUpperInvariant(), message, severity);
            }
        }
        catch { /* Event log is best-effort */ }

        try
        {
            _trayIcon?.ShowNotification("NetMonitor Pro", message);
        }
        catch
        {
            // Tray balloon failed — the event is still stored
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        LogCrash("UI Thread", e.Exception);
        e.Handled = true;
        MessageBox.Show(
            $"An unexpected error occurred:\n\n{e.Exception.Message}\n\nDetails have been logged to crash.log.",
            "NetMonitor Pro — Error",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
    }

    private void OnAppDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
            LogCrash("Background Thread", ex);
        else
            WriteCrashLog($"[{DateTime.Now:O}] NON-CLR EXCEPTION on Background Thread: {e.ExceptionObject}");
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        LogCrash("Async Task", e.Exception?.InnerException ?? e.Exception!);
        e.SetObserved();
    }

    private static void LogCrash(string source, Exception ex)
    {
        var msg = $"[{DateTime.Now:O}] UNHANDLED on {source}:\n" +
                  $"  Type: {ex.GetType().FullName}\n" +
                  $"  Message: {ex.Message}\n" +
                  $"  Stack:\n{ex.StackTrace}\n" +
                  (ex.InnerException != null
                      ? $"  Inner: {ex.InnerException.GetType().FullName}: {ex.InnerException.Message}\n"
                      : "") +
                  new string('-', 60) + "\n";
        WriteCrashLog(msg);
    }

    private static void WriteCrashLog(string text)
    {
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "NetMonitorPro");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "crash.log"), text);
        }
        catch { /* Last resort — can't even log */ }
    }
}

