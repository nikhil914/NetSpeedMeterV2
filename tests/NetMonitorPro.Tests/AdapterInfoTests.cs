using NetMonitorPro.Core.Models;
using Xunit;

namespace NetMonitorPro.Tests;

public class AdapterInfoTests
{
    [Fact]
    public void FormattedDns_JoinsServers()
    {
        var adapter = new AdapterInfo { DnsServers = ["1.1.1.1", "8.8.8.8"] };
        Assert.Equal("1.1.1.1, 8.8.8.8", adapter.FormattedDns);
    }

    [Fact]
    public void FormattedDns_ReturnsNaWhenEmpty()
    {
        var adapter = new AdapterInfo();
        Assert.Equal("N/A", adapter.FormattedDns);
    }

    [Fact]
    public void FormattedSpeed_UnknownWhenNonPositive()
    {
        var adapter = new AdapterInfo { SpeedBps = -1 };
        Assert.Equal("Unknown", adapter.FormattedSpeed);
    }

    [Fact]
    public void FormattedBytes_UsesHumanUnits()
    {
        var adapter = new AdapterInfo { BytesReceived = 2048, BytesSent = 512 };
        Assert.Equal("2.00 KB", adapter.FormattedBytesReceived);
        Assert.Equal("512 B", adapter.FormattedBytesSent);
    }
}
