using NetMonitorPro.Core.Models;

namespace NetMonitorPro.Core.Interfaces;

/// <summary>
/// Contract for real-time network speed monitoring.
/// </summary>
public interface INetworkMonitorService : IDisposable
{
    /// <summary>Fired when new speed statistics are available.</summary>
    event EventHandler<NetworkStats>? StatsUpdated;

    /// <summary>Fired when the adapter list or active adapter changes.</summary>
    event EventHandler? AdaptersChanged;

    /// <summary>Start polling network adapter counters.</summary>
    void StartMonitoring();

    /// <summary>Stop monitoring.</summary>
    void StopMonitoring();

    /// <summary>Re-read adapter selection and polling interval from settings.</summary>
    void ApplySettings();

    /// <summary>Reseed counters after sleep, adapter change, or a long pause.</summary>
    void ResetCounters();

    /// <summary>Refresh the adapter list and notify listeners.</summary>
    void RefreshAdapters();

    /// <summary>Get supported network adapters.</summary>
    List<AdapterInfo> GetAdapters();

    /// <summary>Get the latest snapshot.</summary>
    NetworkStats? LatestStats { get; }

    /// <summary>Whether monitoring is active.</summary>
    bool IsMonitoring { get; }

    /// <summary>Whether the selected adapter currently has a usable link.</summary>
    bool IsConnected { get; }

    /// <summary>Name of the adapter currently being sampled.</summary>
    string ActiveAdapterName { get; }
}
