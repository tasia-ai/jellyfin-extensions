using Jellyfin.Plugin.TasiaWebDav.Services;
using Xunit;

namespace TasiaWebDav.Tests;

public class PhotoDownloadBudgetTests
{
    private const long Mb = 1024 * 1024;

    [Fact]
    public void CanDownload_WithinLimit_ReturnsTrue()
    {
        Assert.True(PhotoDownloadBudget.CanDownload(currentBytes: 10 * Mb, photoSize: 5 * Mb, limitBytes: 1024 * Mb));
    }

    [Fact]
    public void CanDownload_ExactlyAtLimit_ReturnsTrue()
    {
        Assert.True(PhotoDownloadBudget.CanDownload(currentBytes: 100 * Mb, photoSize: 924 * Mb, limitBytes: 1024 * Mb));
    }

    [Fact]
    public void CanDownload_OverLimit_ReturnsFalse()
    {
        Assert.False(PhotoDownloadBudget.CanDownload(currentBytes: 1000 * Mb, photoSize: 100 * Mb, limitBytes: 1024 * Mb));
    }

    [Fact]
    public void CanDownload_ZeroLimitMeansUnlimited()
    {
        Assert.True(PhotoDownloadBudget.CanDownload(currentBytes: 5000 * Mb, photoSize: 5000 * Mb, limitBytes: 0));
    }

    [Fact]
    public void CanDownload_NegativeLimitMeansUnlimited()
    {
        Assert.True(PhotoDownloadBudget.CanDownload(currentBytes: 5000 * Mb, photoSize: 5000 * Mb, limitBytes: -1));
    }

    [Fact]
    public void CanDownload_NegativePhotoSizeTreatedAsZero()
    {
        Assert.True(PhotoDownloadBudget.CanDownload(currentBytes: 1024 * Mb, photoSize: -5, limitBytes: 1024 * Mb));
    }

    [Fact]
    public void HasRoom_PlenyOfSpace_ReturnsTrue()
    {
        Assert.True(PhotoDownloadBudget.HasRoom(availableFreeBytes: 500 * Mb, photoSize: 10 * Mb, reserveBytes: 256 * Mb));
        Assert.False(PhotoDownloadBudget.HasRoom(availableFreeBytes: 100 * Mb, photoSize: 10 * Mb, reserveBytes: 256 * Mb));
    }

    [Fact]
    public void HasRoom_ExactlySizePlusReserve_ReturnsFalse()
    {
        // Strictly greater is required so the reserve stays free after the download.
        Assert.False(PhotoDownloadBudget.HasRoom(availableFreeBytes: 266 * Mb, photoSize: 10 * Mb, reserveBytes: 256 * Mb));
    }

    [Fact]
    public void HasRoom_OneByteAboveReserve_ReturnsTrue()
    {
        Assert.True(PhotoDownloadBudget.HasRoom(availableFreeBytes: 266 * Mb + 1, photoSize: 10 * Mb, reserveBytes: 256 * Mb));
    }
}
