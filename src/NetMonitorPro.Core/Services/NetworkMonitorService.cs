using System.Diagnostics;
using System.Net.NetworkInformation;
using NetMonitorPro.Core.Interfaces;
using NetMonitorPro.Core.Models;

namespace NetMonitorPro.Core.Services;

/// <summary>
/// Monitors network adapter statistics using NetworkInterface API.
/// Polls at configurable intervals and fires StatsUpdated events.
/// </summary>
public sealed class NetworkMonitorService : INetworkMonitorService
{
    private readonly ISettingsService _settings;
    private Timer? _timer;
    private long _prevRecv;
    private long _prevSent;
    private string _selectedAdapter = string.Empty;
    private bool _disposed;
    private readonly object _lock = new();
    private readonly Stopwatch _elapsed = new();
    private int _intervalMs = 1000;

    public event EventHandler<NetworkStats>? StatsUpdated;
    public event EventHandler? AdaptersChanged;
    public NetworkStats? LatestStats { get; private set; }
    public bool IsMonitoring { get; private set; }
    public bool IsConnected { get; private set; }
    public string ActiveAdapterName => _selectedAdapter;

    public NetworkMonitorService(ISettingsService settings)
    {
        _settings = settings;
        NetworkChange.NetworkAddressChanged += OnNetworkChanged;
        NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
    }

    public void StartMonitoring()
    {
        if (IsMonitoring) return;

        ResolveAdapter();
        SeedCounters();

        IsMonitoring = true;
        RestartTimer();
    }

    public void StopMonitoring()
    {
        IsMonitoring = false;
        _timer?.Change(Timeout.Infinite, Timeout.Infinite);
    }

    public void ApplySettings()
    {
        lock (_lock)
        {
            ResolveAdapter();
            SeedCounters();
            if (IsMonitoring)
                RestartTimer();
        }

        AdaptersChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ResetCounters()
    {
        lock (_lock)
        {
            ResolveAdapter();
            SeedCounters();
        }
    }

    public void RefreshAdapters()
    {
        lock (_lock)
        {
            var previous = _selectedAdapter;
            ResolveAdapter();
            if (!string.Equals(previous, _selectedAdapter, StringComparison.OrdinalIgnoreCase))
                SeedCounters();
        }

        AdaptersChanged?.Invoke(this, EventArgs.Empty);
    }

    public List<AdapterInfo> GetAdapters()
    {
        var adapters = new List<AdapterInfo>();

        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            try
            {
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

                var props = ni.GetIPProperties();
                var ipv4 = props.UnicastAddresses
                    .FirstOrDefault(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork);
                var ipv6 = props.UnicastAddresses
                    .FirstOrDefault(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6);

                string mac = "";
                try { mac = FormatMac(ni.GetPhysicalAddress().GetAddressBytes()); }
                catch { /* some adapters don't support MAC */ }

                long speed = 0;
                try { speed = ni.Speed; }
                catch { /* some adapters don't report speed */ }

                var adapter = new AdapterInfo
                {
                    Name = ni.Name,
                    Description = ni.Description,
                    Type = FormatAdapterType(ni),
                    Status = ni.OperationalStatus.ToString(),
                    MacAddress = mac,
                    IPv4Address = ipv4?.Address.ToString() ?? "N/A",
                    IPv4SubnetMask = ipv4?.IPv4Mask?.ToString() ?? "N/A",
                    IPv6Address = ipv6?.Address.ToString() ?? "N/A",
                    DefaultGateway = props.GatewayAddresses.FirstOrDefault()?.Address.ToString() ?? "N/A",
                    DnsServers = props.DnsAddresses.Select(d => d.ToString()).ToList(),
                    SpeedBps = speed
                };

                try
                {
                    var stats = ni.GetIPStatistics();
                    adapter.BytesSent = stats.BytesSent;
                    adapter.BytesReceived = stats.BytesReceived;
                }
                catch { /* Some virtual adapters don't support stats */ }

                adapters.Add(adapter);
            }
            catch
            {
                // Skip adapters that throw on any property access
            }
        }

        return adapters;
    }

    private void RestartTimer()
    {
        _intervalMs = Math.Clamp(_settings.Settings.UpdateIntervalMs, 250, 5000);
        _timer?.Dispose();
        _timer = new Timer(OnTick, null, TimeSpan.FromMilliseconds(_intervalMs), TimeSpan.FromMilliseconds(_intervalMs));
    }

    private void ResolveAdapter()
    {
        var configured = _settings.Settings.SelectedAdapterName;
        if (!string.IsNullOrWhiteSpace(configured) && AdapterExists(configured))
        {
            _selectedAdapter = configured;
            return;
        }

        _selectedAdapter = GetBestAdapter()?.Name ?? string.Empty;
    }

    private void SeedCounters()
    {
        var (recv, sent) = GetCumulativeBytes(_selectedAdapter);
        _prevRecv = recv;
        _prevSent = sent;
        IsConnected = EvaluateConnected();
        _elapsed.Restart();
    }

    private void OnTick(object? state)
    {
        if (_disposed) return;

        lock (_lock)
        {
            try
            {
                if (string.IsNullOrEmpty(_selectedAdapter) || !AdapterIsUp(_selectedAdapter))
                    ResolveAdapter();

                var (recv, sent) = GetCumulativeBytes(_selectedAdapter);
                var downDelta = Math.Max(0, recv - _prevRecv);
                var upDelta = Math.Max(0, sent - _prevSent);

                var intervalSec = _elapsed.Elapsed.TotalSeconds;
                if (intervalSec < 0.05)
                    intervalSec = _intervalMs / 1000.0;

                // A long gap usually means sleep or a stalled timer. Reseed instead of
                // reporting a huge spike from counters that jumped while we were away.
                if (intervalSec > 15)
                {
                    _prevRecv = recv;
                    _prevSent = sent;
                    IsConnected = EvaluateConnected();
                    _elapsed.Restart();
                    return;
                }

                var downPerSec = (long)(downDelta / intervalSec);
                var upPerSec = (long)(upDelta / intervalSec);

                _prevRecv = recv;
                _prevSent = sent;
                IsConnected = EvaluateConnected();
                _elapsed.Restart();

                var stats = new NetworkStats
                {
                    DownloadBytesPerSecond = downPerSec,
                    UploadBytesPerSecond = upPerSec,
                    DownloadBytesDelta = downDelta,
                    UploadBytesDelta = upDelta,
                    TotalBytesReceived = recv,
                    TotalBytesSent = sent,
                    AdapterName = _selectedAdapter,
                    IsConnected = IsConnected,
                    Timestamp = DateTime.Now
                };

                LatestStats = stats;
                StatsUpdated?.Invoke(this, stats);
            }
            catch
            {
                // Adapter may have been removed — skip this tick
            }
        }
    }

    private void OnNetworkChanged(object? sender, EventArgs e) => RefreshAdapters();

    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e) => RefreshAdapters();

    /// <summary>
    /// Returns cumulative bytes (received, sent) for a named adapter, or all adapters combined.
    /// </summary>
    private static (long recv, long sent) GetCumulativeBytes(string adapterName)
    {
        long totalRecv = 0, totalSent = 0;

        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up) continue;
            if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

            if (!string.IsNullOrEmpty(adapterName) && ni.Name != adapterName)
                continue;

            try
            {
                var stats = ni.GetIPStatistics();
                totalRecv += stats.BytesReceived;
                totalSent += stats.BytesSent;
            }
            catch { /* skip unsupported adapters */ }
        }

        return (totalRecv, totalSent);
    }

    private bool EvaluateConnected()
    {
        if (!string.IsNullOrEmpty(_selectedAdapter))
            return AdapterIsUp(_selectedAdapter);

        return GetBestAdapter() != null;
    }

    private static bool AdapterExists(string adapterName)
    {
        return NetworkInterface.GetAllNetworkInterfaces()
            .Any(ni => ni.Name == adapterName && ni.NetworkInterfaceType != NetworkInterfaceType.Loopback);
    }

    private static bool AdapterIsUp(string adapterName)
    {
        try
        {
            var ni = NetworkInterface.GetAllNetworkInterfaces()
                .FirstOrDefault(n => n.Name == adapterName);
            return ni != null && ni.OperationalStatus == OperationalStatus.Up;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Heuristic: pick the first active non-loopback adapter that has a gateway (i.e. internet access).
    /// </summary>
    private static NetworkInterface? GetBestAdapter()
    {
        return NetworkInterface.GetAllNetworkInterfaces()
            .Where(ni => ni.OperationalStatus == OperationalStatus.Up
                         && ni.NetworkInterfaceType != NetworkInterfaceType.Loopback
                         && ni.GetIPProperties().GatewayAddresses.Count > 0)
            .OrderByDescending(ni => ni.Speed)
            .FirstOrDefault();
    }

    private static string FormatAdapterType(NetworkInterface ni)
    {
        var typeName = ni.NetworkInterfaceType.ToString();
        if (int.TryParse(typeName, out _))
            return string.IsNullOrWhiteSpace(ni.Description) ? "Unknown" : ni.Description;
        return typeName;
    }

    private static string FormatMac(byte[] bytes)
    {
        return string.Join("-", bytes.Select(b => b.ToString("X2")));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
        _timer?.Dispose();
    }
}
