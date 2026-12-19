using NetMonitorPro.Core.Interfaces;
using Xunit;
using NetMonitorPro.Core.Models;
using NetMonitorPro.Core.Services;

namespace NetMonitorPro.Tests;

public class AlertServiceTests
{
    [Fact]
    public void DataCap_UsesByteDeltasAndSeededTotals()
    {
        var monitor = new FakeMonitor();
        var settings = new FakeSettings
        {
            Settings =
            {
                AlertOnDataCap = true,
                DailyDataCapGB = 1.0,
                AlertOnDisconnect = false,
                AlertOnSpeedDrop = false
            }
        };

        using var alerts = new AlertService(monitor, settings);
        alerts.SeedTodayUsage(900L * 1024 * 1024, 0);

        string? fired = null;
        alerts.AlertTriggered += (type, _) => fired = type;

        monitor.Raise(new NetworkStats
        {
            DownloadBytesDelta = 200L * 1024 * 1024,
            IsConnected = true
        });

        Assert.Equal("DataCap", fired);
    }

    [Fact]
    public void Disconnect_FiresWhenLinkDrops_NotWhenIdle()
    {
        var monitor = new FakeMonitor();
        var settings = new FakeSettings
        {
            Settings =
            {
                AlertOnDisconnect = true,
                AlertOnDataCap = false,
                AlertOnSpeedDrop = false
            }
        };

        using var alerts = new AlertService(monitor, settings);
        var events = new List<string>();
        alerts.AlertTriggered += (type, _) => events.Add(type);

        monitor.Raise(new NetworkStats { IsConnected = true, DownloadBytesPerSecond = 0 });
        Assert.Empty(events);

        monitor.Raise(new NetworkStats { IsConnected = false });
        Assert.Equal(["Disconnect"], events);
    }

    [Fact]
    public void SpeedDrop_IgnoresIdleTraffic()
    {
        var monitor = new FakeMonitor();
        var settings = new FakeSettings
        {
            Settings =
            {
                AlertOnSpeedDrop = true,
                SpeedDropThresholdMbps = 1.0,
                AlertOnDisconnect = false,
                AlertOnDataCap = false
            }
        };

        using var alerts = new AlertService(monitor, settings);
        string? fired = null;
        alerts.AlertTriggered += (type, _) => fired = type;

        monitor.Raise(new NetworkStats { IsConnected = true, DownloadBytesPerSecond = 0 });
        Assert.Null(fired);

        monitor.Raise(new NetworkStats { IsConnected = true, DownloadBytesPerSecond = 50_000 });
        Assert.Equal("SpeedDrop", fired);
    }

    private sealed class FakeMonitor : INetworkMonitorService
    {
        public event EventHandler<NetworkStats>? StatsUpdated;
        public event EventHandler? AdaptersChanged;
        public NetworkStats? LatestStats { get; private set; }
        public bool IsMonitoring { get; private set; }
        public bool IsConnected { get; private set; } = true;
        public string ActiveAdapterName => "Fake";

        public void Raise(NetworkStats stats)
        {
            LatestStats = stats;
            IsConnected = stats.IsConnected;
            StatsUpdated?.Invoke(this, stats);
        }

        public void StartMonitoring() => IsMonitoring = true;
        public void StopMonitoring() => IsMonitoring = false;
        public void ApplySettings() { }
        public void ResetCounters() { }
        public void RefreshAdapters() => AdaptersChanged?.Invoke(this, EventArgs.Empty);
        public List<AdapterInfo> GetAdapters() => [];
        public void Dispose() { }
    }

    private sealed class FakeSettings : ISettingsService
    {
        public AppSettings Settings { get; set; } = new();
        public event EventHandler? SettingsSaved;
        public void Load() { }
        public void Save() => SettingsSaved?.Invoke(this, EventArgs.Empty);
    }
}
