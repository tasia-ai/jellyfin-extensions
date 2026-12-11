using Jellyfin.Plugin.TasiaWebDav.WebDav;
using Xunit;

namespace TasiaWebDav.Tests;

public class RangeParsingTests
{
    [Theory]
    [InlineData("bytes=0-1023", 0, 1023)]
    [InlineData("bytes=100000000-1000001023", 100000000, 1000001023)]
    [InlineData("bytes=5000-5999", 5000, 5999)]
    public void TryParseRange_Bounded_ReturnsStartAndEnd(string range, long expectedStart, long expectedEnd)
    {
        Assert.True(WebDavClient.TryParseRange(range, out var start, out var end));
        Assert.Equal(expectedStart, start);
        Assert.Equal(expectedEnd, end);
    }

    [Theory]
    [InlineData("bytes=0-")]
    [InlineData("bytes=626500000-")]
    public void TryParseRange_OpenEnded_ReturnsStartOnly(string range)
    {
        Assert.True(WebDavClient.TryParseRange(range, out var start, out var end));
        Assert.NotNull(start);
        Assert.Null(end);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("bytes=-65536")] // suffix: passed through, not parsed here
    [InlineData("bytes=0-511,626000000-626560064")] // multi-range
    [InlineData("items=0-10")]
    [InlineData("bytes=abc-def")]
    public void TryParseRange_Unsupported_ReturnsFalse(string? range)
    {
        Assert.False(WebDavClient.TryParseRange(range, out _, out _));
    }
}
