using NetMonitorPro.Core.Services;
using Xunit;

namespace NetMonitorPro.Tests;

public class UpdateServiceTests
{
    [Theory]
    [InlineData("v1.3.1", 1, 3, 1)]
    [InlineData("1.2.0", 1, 2, 0)]
    [InlineData("V2.0.0", 2, 0, 0)]
    public void ParseVersion_AcceptsTaggedAndPlainVersions(string tag, int major, int minor, int build)
    {
        var version = UpdateService.ParseVersion(tag);
        Assert.Equal(new Version(major, minor, build), version);
    }

    [Fact]
    public void ParseVersion_InvalidTagReturnsZero()
    {
        Assert.Equal(new Version(0, 0, 0), UpdateService.ParseVersion("latest"));
    }
}
