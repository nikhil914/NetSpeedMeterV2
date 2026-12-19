using NetMonitorPro.Core.Models;
using Xunit;

namespace NetMonitorPro.Tests;

public class NetworkStatsTests
{
    [Theory]
    [InlineData(512, "512 B/s")]
    [InlineData(2048, "2.0 KB/s")]
    [InlineData(2 * 1024 * 1024, "2.0 MB/s")]
    public void FormatSpeed_UsesByteUnits(long bytesPerSecond, string expected)
    {
        Assert.Equal(expected, NetworkStats.FormatSpeed(bytesPerSecond));
    }

    [Theory]
    [InlineData(125_000, "1.0 Mbps")]
    [InlineData(1_000, "8.0 Kbps")]
    public void FormatSpeed_UsesBitUnits(long bytesPerSecond, string expected)
    {
        Assert.Equal(expected, NetworkStats.FormatSpeed(bytesPerSecond, useBits: true));
    }

    [Fact]
    public void FormatSpeedParts_SplitsValueAndUnit()
    {
        var (value, unit) = NetworkStats.FormatSpeedParts(1536);
        Assert.Equal(1.5, value, 1);
        Assert.Equal("KB/s", unit);
    }
}
