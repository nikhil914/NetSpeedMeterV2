using CommunityToolkit.Mvvm.ComponentModel;
using NetMonitorPro.Core.Interfaces;
using NetMonitorPro.Core.Models;

namespace NetMonitorPro.App.ViewModels;

/// <summary>
/// Compact taskbar readout for live download/upload speeds and optional CPU/RAM.
/// </summary>
public partial class TaskbarViewModel : ObservableObject, IDisposable
{
    private readonly INetworkMonitorService _monitor;
    private readonly ISettingsService _settings;
    private bool _disposed;

    [ObservableProperty]
    private string _downloadText = "↓ 0 B/s";

    [ObservableProperty]
    private string _uploadText = "↑ 0 B/s";

    [ObservableProperty]
    private string _hardwareText = string.Empty;

    [ObservableProperty]
    private bool _showHardwareMetrics;

    public TaskbarViewModel(INetworkMonitorService monitor, ISettingsService settings)
    {
        _monitor = monitor;
        _settings = settings;
        ShowHardwareMetrics = settings.Settings.ShowHardwareMetrics;
        _monitor.StatsUpdated += OnStatsUpdated;
        _settings.SettingsSaved += OnSettingsSaved;
    }

    public void UpdateHardware(float cpuPercent, float ramPercent)
    {
        if (!ShowHardwareMetrics)
        {
            HardwareText = string.Empty;
            return;
        }

        HardwareText = $"CPU {cpuPercent:F0}%  RAM {ramPercent:F0}%";
    }

    private void OnStatsUpdated(object? sender, NetworkStats stats)
    {
        var useBits = _settings.Settings.SpeedUnitBits;
        DownloadText = "↓ " + NetworkStats.FormatSpeed(stats.DownloadBytesPerSecond, useBits);
        UploadText = "↑ " + NetworkStats.FormatSpeed(stats.UploadBytesPerSecond, useBits);
    }

    private void OnSettingsSaved(object? sender, EventArgs e)
    {
        ShowHardwareMetrics = _settings.Settings.ShowHardwareMetrics;
        if (!ShowHardwareMetrics)
            HardwareText = string.Empty;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _monitor.StatsUpdated -= OnStatsUpdated;
        _settings.SettingsSaved -= OnSettingsSaved;
    }
}
