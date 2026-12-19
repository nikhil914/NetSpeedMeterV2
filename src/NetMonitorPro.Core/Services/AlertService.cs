using NetMonitorPro.Core.Interfaces;
using NetMonitorPro.Core.Models;

namespace NetMonitorPro.Core.Services;

/// <summary>
/// Monitors network conditions and fires alerts based on user thresholds:
/// - Speed drops below threshold
/// - Daily data cap exceeded
/// - Network disconnect detected
/// </summary>
public sealed class AlertService : IDisposable
{
    private readonly INetworkMonitorService _monitor;
    private readonly ISettingsService _settings;
    private bool _disposed;
    private bool _wasConnected = true;
    private readonly Dictionary<string, DateTime> _lastAlertByType = new(StringComparer.OrdinalIgnoreCase);
    private long _todayBytesDown;
    private long _todayBytesUp;
    private DateTime _todayDate = DateTime.Today;
    private bool _seeded;

    /// Fires when an alert condition is detected: (alertType, message)
    public event Action<string, string>? AlertTriggered;

    public AlertService(INetworkMonitorService monitor, ISettingsService settings)
    {
        _monitor = monitor;
        _settings = settings;
        _monitor.StatsUpdated += OnStatsUpdated;
    }

    /// <summary>
    /// Seeds today's usage from persisted totals so the data-cap alert
    /// includes traffic recorded before this process started.
    /// </summary>
    public void SeedTodayUsage(long bytesDown, long bytesUp)
    {
        _todayBytesDown = Math.Max(0, bytesDown);
        _todayBytesUp = Math.Max(0, bytesUp);
        _todayDate = DateTime.Today;
        _seeded = true;
    }

    private void OnStatsUpdated(object? sender, NetworkStats stats)
    {
        if (_disposed) return;

        var s = _settings.Settings;

        if (DateTime.Today != _todayDate)
        {
            _todayDate = DateTime.Today;
            _todayBytesDown = 0;
            _todayBytesUp = 0;
        }

        _todayBytesDown += Math.Max(0, stats.DownloadBytesDelta);
        _todayBytesUp += Math.Max(0, stats.UploadBytesDelta);

        bool isConnected = stats.IsConnected;
        if (s.AlertOnDisconnect && _wasConnected && !isConnected)
        {
            FireAlert("Disconnect", "Network connection lost.");
        }
        _wasConnected = isConnected;

        if (s.AlertOnSpeedDrop && isConnected)
        {
            double currentMbps = stats.DownloadBytesPerSecond * 8.0 / 1_000_000.0;
            // Ignore idle links. A drop is only meaningful while traffic is flowing.
            if (currentMbps > 0.05 && currentMbps < s.SpeedDropThresholdMbps)
            {
                FireAlert("SpeedDrop", $"Speed dropped to {currentMbps:F1} Mbps (threshold: {s.SpeedDropThresholdMbps} Mbps)");
            }
        }

        if (s.AlertOnDataCap)
        {
            double totalGB = (_todayBytesDown + _todayBytesUp) / (1024.0 * 1024.0 * 1024.0);
            if (totalGB >= s.DailyDataCapGB)
            {
                FireAlert("DataCap", $"Daily data cap reached: {totalGB:F2} GB / {s.DailyDataCapGB:F1} GB");
            }
        }
    }

    private void FireAlert(string type, string message)
    {
        if (_lastAlertByType.TryGetValue(type, out var last) &&
            (DateTime.Now - last).TotalSeconds < 30)
        {
            return;
        }

        _lastAlertByType[type] = DateTime.Now;
        AlertTriggered?.Invoke(type, message);
    }

    public bool IsSeeded => _seeded;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _monitor.StatsUpdated -= OnStatsUpdated;
    }
}
