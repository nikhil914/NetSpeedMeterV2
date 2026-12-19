using System.Net.Http.Headers;
using System.Text.Json;

namespace NetMonitorPro.Core.Services;

/// <summary>
/// Checks GitHub Releases for a newer NetMonitor Pro installer and downloads it.
/// </summary>
public sealed class UpdateService : IDisposable
{
    public const string LatestReleaseUrl =
        "https://api.github.com/repos/nikhil914/NetSpeedMeterV2/releases/latest";

    private readonly HttpClient _http;
    private bool _disposed;

    public UpdateService()
    {
        _http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("NetMonitorPro", "1.3.1"));
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
    }

    public async Task<UpdateCheckResult> CheckAsync(Version currentVersion, CancellationToken ct = default)
    {
        using var response = await _http.GetAsync(LatestReleaseUrl, ct);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        var root = doc.RootElement;

        var tag = root.GetProperty("tag_name").GetString() ?? "";
        var latest = ParseVersion(tag);
        string? installerUrl = null;
        string? installerName = null;

        if (root.TryGetProperty("assets", out var assets))
        {
            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.GetProperty("name").GetString() ?? "";
                if (name.Equals("NetMonitorPro_Setup.exe", StringComparison.OrdinalIgnoreCase))
                {
                    installerName = name;
                    installerUrl = asset.GetProperty("browser_download_url").GetString();
                    break;
                }
            }
        }

        return new UpdateCheckResult
        {
            CurrentVersion = currentVersion,
            LatestVersion = latest,
            LatestTag = tag,
            InstallerUrl = installerUrl,
            InstallerFileName = installerName ?? "NetMonitorPro_Setup.exe",
            ReleaseUrl = root.TryGetProperty("html_url", out var html) ? html.GetString() : null,
            IsUpdateAvailable = latest > currentVersion && !string.IsNullOrWhiteSpace(installerUrl)
        };
    }

    public async Task<string> DownloadInstallerAsync(UpdateCheckResult update, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(update.InstallerUrl))
            throw new InvalidOperationException("No installer asset is available for this release.");

        var dir = Path.Combine(Path.GetTempPath(), "NetMonitorProUpdate");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, update.InstallerFileName);

        using var response = await _http.GetAsync(update.InstallerUrl, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();

        await using var input = await response.Content.ReadAsStreamAsync(ct);
        await using var output = File.Create(path);
        await input.CopyToAsync(output, ct);
        return path;
    }

    public static Version ParseVersion(string tag)
    {
        var cleaned = tag.Trim().TrimStart('v', 'V');
        return Version.TryParse(cleaned, out var version) ? version : new Version(0, 0, 0);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _http.Dispose();
    }
}

public sealed class UpdateCheckResult
{
    public Version CurrentVersion { get; init; } = new(0, 0, 0);
    public Version LatestVersion { get; init; } = new(0, 0, 0);
    public string LatestTag { get; init; } = "";
    public string? InstallerUrl { get; init; }
    public string InstallerFileName { get; init; } = "NetMonitorPro_Setup.exe";
    public string? ReleaseUrl { get; init; }
    public bool IsUpdateAvailable { get; init; }
}
